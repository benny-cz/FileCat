namespace FileCat.Archives.Writing;

internal sealed partial class CabLzxEncoder
{
    // One length-limited tree at a time. The largest CAB main tree has 656
    // symbols; every package and merge level fits these constructor arrays.
    private readonly PackageWorkspace packageWorkspace = new();
    private readonly TreeOp[] treeOperations = new TreeOp[2 * 656];
    private readonly int[] treeCounts = new int[20];
    private readonly byte[] treePreLengths = new byte[20];
    private readonly Code[] treePreCodes = new Code[20];

    private void SendLengths(WordWriter writer, Span<byte> old, ReadOnlySpan<byte> fresh, CancellationToken ct)
    {
        int work = 0;
        int operationCount = BuildTreeOperations(old, fresh, treeOperations, ref work, ct);
        fresh.CopyTo(old);
        Array.Clear(treeCounts);
        for (int i = 0; i < operationCount; i++)
        {
            if ((++work & (CancelEveryCalls - 1)) == 0) ct.ThrowIfCancellationRequested();
            treeCounts[treeOperations[i].Symbol]++;
        }
        packageWorkspace.Build(treeCounts, 15, treePreLengths, ct);
        foreach (byte size in treePreLengths) writer.Bits(size, 4);
        Canonical(treePreLengths, treePreCodes, ct);
        for (int i = 0; i < operationCount; i++)
        {
            if ((++work & (CancelEveryCalls - 1)) == 0) ct.ThrowIfCancellationRequested();
            TreeOp operation = treeOperations[i];
            writer.Put(treePreCodes[operation.Symbol]);
            writer.Bits((uint)operation.Extra, operation.Bits);
        }
    }

    internal static int BuildTreeOperations(ReadOnlySpan<byte> old, ReadOnlySpan<byte> fresh,
        Span<TreeOp> operations, ref int work, CancellationToken ct)
    {
        int operationCount = 0;
        for (int i = 0; i < fresh.Length;)
        {
            if ((++work & (CancelEveryCalls - 1)) == 0) ct.ThrowIfCancellationRequested();
            byte value = fresh[i];
            int run = 1;
            while (i + run < fresh.Length && fresh[i + run] == value) run++;
            if (value == 0 && run >= 20)
            {
                run = Math.Min(run, 51);
                operations[operationCount++] = new(18, run - 20, 5);
            }
            else if (value == 0 && run >= 4)
            {
                run = Math.Min(run, 19);
                operations[operationCount++] = new(17, run - 4, 4);
            }
            else
            {
                if (run >= 4) run = Math.Min(run, 5);
                int delta = (old[i] - value + 17) % 17;
                if (run >= 4)
                {
                    operations[operationCount++] = new(19, run - 4, 1);
                    operations[operationCount++] = new(delta);
                }
                else { run = 1; operations[operationCount++] = new(delta); }
            }
            i += run;
        }
        if (operationCount > operations.Length)
            throw new InvalidOperationException("The LZX tree operation workspace is too small.");
        return operationCount;
    }

    private sealed class PackageWorkspace
    {
        private const int MaxSymbols = 656;
        private readonly PackageLeaf[] leaves = new PackageLeaf[MaxSymbols];
        private readonly PackageNode[] nodes = new PackageNode[MaxSymbols * 16];
        private readonly int[] firstLevel = new int[MaxSymbols * 2];
        private readonly int[] secondLevel = new int[MaxSymbols * 2];
        private readonly int[] stack = new int[MaxSymbols * 2 + 32];

        internal void Build(ReadOnlySpan<int> counts, int limit, Span<byte> output, CancellationToken ct)
        {
            if (counts.Length < 2 || counts.Length > MaxSymbols || output.Length != counts.Length ||
                limit is < 1 or > 16 || counts.Length > 1 << limit)
                throw new ArgumentOutOfRangeException(nameof(limit));
            output.Clear();
            int leafCount = 0, work = 0;
            for (int symbol = 0; symbol < counts.Length; symbol++)
            {
                if ((++work & (CancelEveryCalls - 1)) == 0) ct.ThrowIfCancellationRequested();
                int count = counts[symbol];
                if (count < 0) throw new ArgumentOutOfRangeException(nameof(counts));
                if (count != 0) leaves[leafCount++] = new(count, symbol);
            }
            if (leafCount <= 1)
            {
                int symbol = leafCount == 0 ? 0 : leaves[0].Symbol;
                output[symbol] = 1;
                output[symbol == 0 ? 1 : 0] = 1;
                return;
            }
            SortLeaves(leaves, leafCount, ct, ref work);
            int nodeCount = leafCount, levelCount = leafCount;
            int[] current = firstLevel, next = secondLevel;
            for (int i = 0; i < leafCount; i++)
            {
                nodes[i] = new(leaves[i].Weight, leaves[i].Symbol, -1, -1);
                current[i] = i;
            }
            for (int depth = 1; depth < limit; depth++)
            {
                ct.ThrowIfCancellationRequested();
                int packageCount = levelCount / 2, packageStart = nodeCount;
                if (nodeCount > nodes.Length - packageCount)
                    throw new InvalidOperationException("The LZX package workspace is too small.");
                for (int i = 0; i < packageCount; i++)
                {
                    if ((++work & (CancelEveryCalls - 1)) == 0) ct.ThrowIfCancellationRequested();
                    int left = current[2 * i], right = current[2 * i + 1];
                    nodes[nodeCount++] = new(checked(nodes[left].Weight + nodes[right].Weight), -1, left, right);
                }
                int leaf = 0, package = 0;
                for (int i = 0; i < leafCount + packageCount; i++)
                {
                    if ((++work & (CancelEveryCalls - 1)) == 0) ct.ThrowIfCancellationRequested();
                    next[i] = package == packageCount || leaf < leafCount &&
                        nodes[leaf].Weight <= nodes[packageStart + package].Weight
                        ? leaf++ : packageStart + package++;
                }
                levelCount = leafCount + packageCount;
                (current, next) = (next, current);
            }
            int stackCount = 0;
            for (int i = 0; i < 2 * leafCount - 2; i++) stack[stackCount++] = current[i];
            while (stackCount != 0)
            {
                if ((++work & (CancelEveryCalls - 1)) == 0) ct.ThrowIfCancellationRequested();
                PackageNode node = nodes[stack[--stackCount]];
                if (node.Symbol >= 0) output[node.Symbol]++;
                else
                {
                    if (stackCount > stack.Length - 2)
                        throw new InvalidOperationException("The LZX package stack is too small.");
                    stack[stackCount++] = node.Left;
                    stack[stackCount++] = node.Right;
                }
            }
            foreach (byte size in output)
                if (size > limit) throw new InvalidOperationException("The LZX code exceeds its length limit.");
        }

        private static void SortLeaves(PackageLeaf[] values, int count, CancellationToken ct, ref int work)
        {
            for (int root = count / 2 - 1; root >= 0; root--)
                SiftDown(values, root, count, ct, ref work);
            for (int end = count - 1; end > 0; end--)
            {
                (values[0], values[end]) = (values[end], values[0]);
                SiftDown(values, 0, end, ct, ref work);
            }
        }

        private static void SiftDown(PackageLeaf[] values, int root, int count,
            CancellationToken ct, ref int work)
        {
            while (2 * root + 1 < count)
            {
                if ((++work & (CancelEveryCalls - 1)) == 0) ct.ThrowIfCancellationRequested();
                int child = 2 * root + 1;
                if (child + 1 < count && Compare(values[child], values[child + 1]) < 0) child++;
                if (Compare(values[root], values[child]) >= 0) break;
                (values[root], values[child]) = (values[child], values[root]);
                root = child;
            }
        }

        private static int Compare(PackageLeaf a, PackageLeaf b) =>
            a.Weight != b.Weight ? a.Weight.CompareTo(b.Weight) : a.Symbol.CompareTo(b.Symbol);

        private readonly record struct PackageLeaf(int Weight, int Symbol);
        private readonly record struct PackageNode(long Weight, int Symbol, int Left, int Right);
    }

    internal byte[] WorkspaceLengthsForTest(ReadOnlySpan<int> counts, int limit)
    {
        var output = new byte[counts.Length];
        packageWorkspace.Build(counts, limit, output, default);
        return output;
    }
}
