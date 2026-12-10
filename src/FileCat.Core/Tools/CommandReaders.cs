using System.Text;
using System.Text.RegularExpressions;

namespace FileCat.Core.Tools;

/// <summary>
/// The words of one command that its program parses again, as code or as a command line of its own (H-19, review rounds
/// 2 to 5): only those words have to take plain names. Each known reader's options are parsed as that program parses
/// them: clusters (-Bc, -pe, -lc, -oc), values attached to their option (-e'…', -p22) or given as --opt=value, long
/// options shortened to a prefix, options after operands where the program reorders them, a lone - or + in a shell, and
/// "--". Where the grammar leaves doubt, the reading checks more words, never fewer: a value option this reader does not
/// know may take the next word, so scanning goes on where a code option follows; bash's and zsh's readings of -o are
/// both taken.
/// <para>
/// The readers: POSIX shells, csh and tcsh (the code of -c, not a script's arguments, and a script made by a process
/// substitution), fish (-c, -C), cmd (every word), Windows PowerShell (-Command, its default, and -EncodedCommand), pwsh
/// (-Command, -CommandWithArgs's code and -EncodedCommand; -File, its default, passes names as they are), wsl without
/// --exec, ssh, autossh and rsh (the remote command, and ssh options naming a command), inline code (python -c, perl
/// -e -E and -F -M -m in their own word, ruby -e, node and bun -e -p, deno eval, php -r -B -R -E, lua -e, osascript -e,
/// R and Rscript -e, julia -e -E), awk's program, -e, --source and -W source=, sed's script, make's operands with '=' and
/// --eval, su, runuser and script -c, flock -c, sg's command, sudo -s and -i, watch without -x, env -S (whose string env
/// reads again, options included), parallel's command, runas's program string, and in a shell line eval, trap and
/// cmd's call. Wrappers run a command that is read the same way: env, nice, nohup, sudo, doas, pkexec, time, timeout,
/// ionice, chrt, taskset, stdbuf, xargs, flock, unbuffer, caffeinate, setsid, chroot, sshpass, strace, ltrace, valgrind,
/// xvfb-run, unshare, nsenter, firejail, systemd-run, torsocks, proxychains, catchsegv, busybox, exec, command, builtin,
/// find -exec, docker and podman exec, kubectl exec, and cmd's start. Past eight wrappers, the rest is one command line.
/// </para>
/// <para>
/// Any other program receives its words as they are. One that evaluates an argument itself (a script that calls eval,
/// python -m timeit, gdb -ex, vim -c, docker run's command, a legacy scp or an old rsync's remote path, a program named
/// by a variable, a wrapper not listed here) is beyond what the planner can know.
/// </para>
/// </summary>
internal static class CommandReaders
{
    /// <summary>How a reader parses its words: as a command line it splits into words (a shell's), as a command line it
    /// sends to a remote shell (ssh's), as code, as a make variable's value, or as the program it runs (a script made by a
    /// process substitution), where no name may go at all.</summary>
    internal enum Kind { CommandLine, Remote, Code, Make, Program }

    /// <summary>A reader, by the name it was called; the indexes of the words it parses again; whether it reads '\' as an
    /// escape; what to do instead; characters it refuses besides those that are not plain; and whether a name must stand
    /// inside quotes in its code (Perl, where a bare qx:…: runs a program).</summary>
    internal sealed record Reading(string Name, Kind Kind, IReadOnlyList<int> Words, bool Escapes, string Way, string Forbidden = "",
        bool Quoted = false);

    /// <summary>A command of a shell line: its words, and the words and text that reach its standard input from the line
    /// itself (the commands a pipe comes from, a here-string, a here-document).</summary>
    internal sealed record ShellCommand(List<string> Words, List<string> Feed);

    /// <summary>Shells, for the rule on network folders (H-19).</summary>
    internal static readonly HashSet<string> Shells = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "powershell", "pwsh", "bash", "sh", "zsh", "dash", "ksh", "fish", "wsl", "csh", "tcsh", "ash", "mksh", "busybox", "yash",
    };

    /// <summary>
    /// The readers in the command made of <paramref name="words"/>[<paramref name="start"/>..<paramref name="end"/>).
    /// <paramref name="program"/> is the resolved program of its first word where one is known (program mode); otherwise
    /// that word names it.
    /// </summary>
    internal static List<Reading> Find(string program, IReadOnlyList<string> words, int start, int end, bool shellMode)
    {
        var found = new List<Reading>();
        Read(found, program, words, start, Math.Min(end, words.Count), shellMode, 0);
        return found;
    }

    /// <summary>Whether a make operand is a variable assignment as written (NAME=…, NAME:=…).</summary>
    internal static bool IsMakeAssignment(string word) => MakeAssignment.IsMatch(word);

    private const string PlainWay = "Only plain names can go there.";
    private const string CodeWay = "Pass the name as an argument of its own, after the code.";
    private const string RemoteWay = "The remote shell parses that line again in either mode: only plain names can go there.";
    private const string PowerShellWay = "Put the command in a script and run it with -File, which passes names to it as they are.";
    private const string ProgramWay = "Pass the name as an argument instead: no name can go into the code a program runs.";

    private static readonly Regex ShellName = new(@"^(sh|bash|rbash|zsh|dash|ksh|ksh93|mksh|lksh|oksh|loksh|pdksh|ash|yash|posh|csh|tcsh)$", RegexOptions.CultureInvariant);
    private static readonly Regex PythonName = new(@"^(py|pyw|python\d*(\.\d+)*w?|pypy\d*(\.\d+)*|ipython\d*)$", RegexOptions.CultureInvariant);
    private static readonly Regex PerlName = new(@"^perl\d*(\.\d+)*$", RegexOptions.CultureInvariant);
    private static readonly Regex RubyName = new(@"^(j|truffle)?ruby\d*(\.\d+)*$", RegexOptions.CultureInvariant);
    private static readonly Regex NodeName = new(@"^(node|nodejs)\d*$|^bun$", RegexOptions.CultureInvariant);
    private static readonly Regex PhpName = new(@"^php\d*(\.\d+)*(-cli)?$", RegexOptions.CultureInvariant);
    private static readonly Regex LuaName = new(@"^(lua\d*(\.\d+)*|luajit)$", RegexOptions.CultureInvariant);
    private static readonly Regex JuliaName = new(@"^julia\d*(\.\d+)*$", RegexOptions.CultureInvariant);
    private static readonly Regex AwkName = new(@"^(awk|gawk|mawk|nawk|goawk|original-awk|bwk-awk)$", RegexOptions.CultureInvariant);
    private static readonly Regex SedName = new(@"^g?sed$", RegexOptions.CultureInvariant);
    private static readonly Regex MakeName = new(@"^(make|gmake|bmake|pmake|mingw32-make)$", RegexOptions.CultureInvariant);

    /// <summary>A shell variable assignment before a command (NAME=value, NAME+=value).</summary>
    private static readonly Regex Assignment = new(@"^[A-Za-z_][A-Za-z0-9_]*\+?=", RegexOptions.CultureInvariant);

    /// <summary>A make variable assignment on its command line (NAME=, NAME:=, NAME::=, NAME+=, NAME?=, NAME!=).</summary>
    private static readonly Regex MakeAssignment = new(@"^[^\s=:+?!#$()]+\s*(:{1,3}|\+|\?|!)?=", RegexOptions.CultureInvariant);

    /// <summary>
    /// A program's options. Code: letters whose value (the rest of the word, or the next word) is code. RestCode: letters
    /// whose value is the rest of their own word only, and code (perl -F, -M). Values: letters that take a value, attached
    /// or as the next word (unless that word looks like an option). Rest: letters that take the rest of their word only.
    /// Digits: letters followed by optional digits, after which the cluster goes on (perl -l, -0). Stop: letters whose value
    /// ends the options (python -m). Flags: the letters known to take no value; where it is given, a cluster that ends in
    /// another letter, or a long option not known, may have taken the next word. EndLong: long options after which only
    /// operands follow. CodeEnds: options end after the code (python -c). NoAttached: a cluster's letters never take the
    /// rest of their word (node's -pe is -p and -e). Plus: +o options. Permute: options may follow operands.
    /// </summary>
    private sealed record Grammar(string Code = "", string Values = "", string Rest = "", string Digits = "", string Stop = "",
        string RestCode = "", string? Flags = null, string[]? CodeLong = null, string[]? ValueLong = null, string[]? LongFlags = null,
        string[]? FlagPrefixes = null, string[]? EndLong = null, bool CodeEnds = false, bool NoAttached = false, bool Plus = false,
        bool Permute = false);

    private static readonly Grammar Plain = new();
    private static readonly Grammar ShellOptions = new(Values: "oO", Plus: true, ValueLong: ["--rcfile", "--init-file"]);
    private static readonly Grammar Fish = new(Code: "cC", Values: "dofp", CodeLong: ["--command", "--init-command"],
        ValueLong: ["--debug", "--debug-output", "--features", "--profile", "--profile-startup", "--debug-stack-frames"]);
    private static readonly Grammar Python = new(Code: "c", Values: "WX", Stop: "m", Flags: "bBdEhiIOPqsSuvVxR?0123456789.:-",
        ValueLong: ["--check-hash-based-pycs"], LongFlags: ["--help", "--version", "--help-env", "--help-xoptions", "--help-all"], CodeEnds: true);
    private static readonly Grammar Perl = new(Code: "eE", RestCode: "FMm", Values: "I", Rest: "ixdDCV", Digits: "0l", Flags: "acfhnpsStTuUvwWX");
    private static readonly Grammar Ruby = new(Code: "e", Values: "rICEFX", Rest: "xiTKW", Digits: "0", Flags: "acdhlnpsSUvwy",
        ValueLong: ["--enable", "--disable", "--encoding", "--external-encoding", "--internal-encoding", "--dump", "--backtrace-limit",
            "--crash-report", "--parser"],
        LongFlags: ["--verbose", "--version", "--help", "--copyright", "--yjit", "--jit", "--rjit"]);
    private static readonly Grammar Node = new(Code: "ep", Values: "rC", Flags: "cihv", CodeLong: ["--eval", "--print"], NoAttached: true,
        ValueLong: ["--require", "--import", "--loader", "--experimental-loader", "--conditions", "--title", "--input-type", "--env-file",
            "--env-file-if-exists", "--icu-data-dir", "--openssl-config", "--redirect-warnings", "--diagnostic-dir", "--report-dir",
            "--report-directory", "--report-filename", "--report-signal", "--secure-heap", "--secure-heap-min", "--test-reporter",
            "--test-reporter-destination", "--test-name-pattern", "--test-skip-pattern", "--test-concurrency", "--test-timeout",
            "--test-shard", "--watch-path", "--disable-warning", "--localstorage-file", "--experimental-config-file",
            "--heapsnapshot-signal", "--cpu-prof-dir", "--cpu-prof-name", "--heap-prof-dir", "--heap-prof-name", "--dns-result-order",
            "--unhandled-rejections", "--max-http-header-size", "--trace-event-categories", "--trace-event-file-pattern",
            "--tls-cipher-list", "--tls-keylog", "--snapshot-blob", "--inspect-port", "--debug-port", "--run", "--experimental-policy",
            "--policy-integrity", "--v8-pool-size", "--stack-trace-limit", "--inspect-publish-uid"],
        LongFlags: ["--help", "--version", "--check", "--interactive", "--inspect", "--inspect-brk", "--inspect-wait", "--watch",
            "--watch-preserve-output", "--test", "--test-only", "--abort-on-uncaught-exception", "--preserve-symlinks",
            "--preserve-symlinks-main", "--pending-deprecation", "--throw-deprecation", "--jitless", "--expose-gc", "--frozen-intrinsics",
            "--zero-fill-buffers", "--use-openssl-ca", "--use-bundled-ca", "--insecure-http-parser", "--force-fips", "--enable-fips",
            "--cpu-prof", "--heap-prof", "--prof", "--prof-process", "--completion-bash", "--v8-options", "--build-snapshot"],
        FlagPrefixes: ["--no-", "--experimental-", "--harmony", "--trace-", "--report-on", "--report-compact", "--report-uncaught"]);
    private static readonly Grammar Php = new(Code: "rBRE", Values: "cdfFtzS", Flags: "aCehHilmnqsvw",
        CodeLong: ["--run", "--process-begin", "--process-code", "--process-end"],
        ValueLong: ["--php-ini", "--define", "--file", "--process-file", "--docroot", "--zend-extension", "--server", "--rf", "--rc",
            "--re", "--rz", "--ri", "--rfunction", "--rclass", "--rextension", "--rzendextension", "--rextinfo"],
        LongFlags: ["--ini", "--info", "--modules", "--version", "--help", "--syntax-check", "--no-php-ini", "--no-chdir", "--interactive",
            "--hide-args", "--strip", "--no-header"]);
    private static readonly Grammar Lua = new(Code: "e", Values: "lj", Rest: "O", Flags: "ivEWb");
    private static readonly Grammar Osascript = new(Code: "e", Values: "ls", Flags: "i");
    private static readonly Grammar RLanguage = new(Code: "e", Values: "fdg", Flags: "qs", Permute: true, EndLong: ["--args"],
        LongFlags: ["--vanilla", "--slave", "--no-save", "--save", "--no-environ", "--no-site-file", "--no-init-file", "--restore",
            "--no-restore", "--no-restore-data", "--no-restore-history", "--quiet", "--silent", "--verbose", "--version", "--help",
            "--interactive", "--no-echo", "--no-readline"]);
    private static readonly Grammar Rscript = new(Code: "e", Flags: "", LongFlags: ["--verbose", "--version", "--help"]);
    private static readonly Grammar Julia = new(Code: "eE", Values: "LJCptH", Rest: "Og", Flags: "iqvh", CodeLong: ["--eval", "--print"],
        ValueLong: ["--load", "--sysimage", "--cpu-target", "--procs", "--threads", "--machine-file", "--home"]);
    private static readonly Grammar Deno = new(Values: "c", ValueLong: ["--ext", "--import-map", "--config", "--log-level", "--v8-flags",
        "--seed", "--env-file", "--location", "--cert", "--lock"]);
    private static readonly Grammar Awk = new(Code: "e", Values: "FvfiElW", Rest: "dDLop", CodeLong: ["--source"],
        ValueLong: ["--field-separator", "--assign", "--file", "--include", "--load", "--exec"]);
    private static readonly Grammar Ssh = new(Values: "BbcDEeFIiJLlmOoPpQRSWw");
    private static readonly Grammar Autossh = new(Values: "BbcDEeFIiJLlmOoPpQRSWwM");
    private static readonly Grammar Rsh = new(Values: "l");
    private static readonly Grammar Env = new(Code: "S", Values: "uC", CodeLong: ["--split-string"], ValueLong: ["--unset", "--chdir"]);
    private static readonly Grammar Sudo = new(Values: "aCcDghpRrtTUu", ValueLong: ["--close-from", "--chdir", "--chroot", "--group",
        "--host", "--prompt", "--role", "--type", "--command-timeout", "--other-user", "--user", "--auth-type", "--login-class"]);
    private static readonly Grammar Su = new(Code: "cC", Values: "sgGw", CodeLong: ["--command", "--session-command"],
        ValueLong: ["--shell", "--group", "--supp-group", "--whitelist-environment"], Permute: true);
    private static readonly Grammar ScriptLinux = new(Code: "c", Values: "EIOBTmo", Rest: "t", CodeLong: ["--command"],
        ValueLong: ["--echo", "--log-in", "--log-out", "--log-io", "--log-timing", "--logging-format", "--output-limit"], Permute: true);
    private static readonly Grammar ScriptBsd = new(Values: "Ft");
    private static readonly Grammar Flock = new(Values: "wE", ValueLong: ["--wait", "--timeout", "--conflict-exit-code"]);
    private static readonly Grammar Watch = new(Values: "nq", Rest: "d", ValueLong: ["--interval", "--equexit"]);
    private static readonly Grammar DockerGlobal = new(Values: "Hcl", ValueLong: ["--host", "--context", "--config", "--log-level",
        "--tlscacert", "--tlscert", "--tlskey"]);
    private static readonly Grammar DockerExec = new(Values: "euw", ValueLong: ["--env", "--env-file", "--user", "--workdir", "--detach-keys",
        "--preserve-fds"]);
    private static readonly Grammar Make = new(Code: "E", Values: "CfIoW", CodeLong: ["--eval"], Permute: true,
        ValueLong: ["--directory", "--file", "--makefile", "--include-dir", "--old-file", "--assume-old", "--what-if", "--new-file", "--assume-new"]);

    /// <summary>Programs that run the command after their options (and after as many words as they take first).</summary>
    private sealed record Wrapper(Grammar Grammar, int Positionals = 0);

    private static readonly Dictionary<string, Wrapper> Wrappers = new(StringComparer.Ordinal)
    {
        ["nice"] = new(new(Values: "n", ValueLong: ["--adjustment"])),
        ["nohup"] = new(Plain),
        ["time"] = new(new(Values: "fo", ValueLong: ["--format", "--output"])),
        ["timeout"] = new(new(Values: "ks", ValueLong: ["--kill-after", "--signal"]), 1),
        ["ionice"] = new(new(Values: "cnpPu", ValueLong: ["--class", "--classdata", "--pid", "--pgid", "--uid"])),
        ["chrt"] = new(new(Values: "TPD", ValueLong: ["--sched-runtime", "--sched-period", "--sched-deadline"]), 1),
        ["taskset"] = new(Plain, 1),
        ["stdbuf"] = new(new(Values: "ioe", ValueLong: ["--input", "--output", "--error"])),
        ["xargs"] = new(new(Values: "adEILnPs", Rest: "eil", ValueLong: ["--arg-file", "--delimiter", "--max-lines", "--max-args",
            "--max-procs", "--max-chars", "--process-slot-var"])),
        ["unbuffer"] = new(Plain),
        ["caffeinate"] = new(new(Values: "tw")),
        ["setsid"] = new(Plain),
        ["chroot"] = new(new(ValueLong: ["--userspec", "--groups"]), 1),
        ["doas"] = new(new(Values: "Cu")),
        ["pkexec"] = new(new(ValueLong: ["--user"])),
        ["sshpass"] = new(new(Values: "fdpP")),
        ["strace"] = new(new(Values: "abeEIoOpPsSuUX", ValueLong: ["--output", "--trace", "--signal", "--status", "--attach", "--user", "--env",
            "--string-limit", "--columns", "--decode-fds", "--trace-path"])),
        ["ltrace"] = new(new(Values: "aAeFlnopsuwx", ValueLong: ["--output", "--library", "--indent", "--align"])),
        ["valgrind"] = new(Plain),
        ["xvfb-run"] = new(new(Values: "efnpsw", ValueLong: ["--error-file", "--auth-file", "--server-num", "--xauth-protocol",
            "--server-args", "--wait"])),
        ["unshare"] = new(new(Values: "SGRw", ValueLong: ["--setuid", "--setgid", "--root", "--wd", "--map-user", "--map-group",
            "--propagation", "--kill-child"])),
        ["nsenter"] = new(new(Values: "tSG", Rest: "rw", ValueLong: ["--target", "--setuid", "--setgid"])),
        ["firejail"] = new(Plain),
        ["systemd-run"] = new(new(Values: "pEuMH", ValueLong: ["--property", "--setenv", "--unit", "--machine", "--host", "--description",
            "--slice", "--working-directory", "--uid", "--gid", "--nice", "--on-active", "--on-boot", "--on-calendar", "--timer-property",
            "--path-property", "--socket-property", "--service-type"])),
        ["torsocks"] = new(new(Values: "uapP")),
        ["proxychains"] = new(new(Values: "f")),
        ["proxychains4"] = new(new(Values: "f")),
        ["catchsegv"] = new(Plain),
        ["exec"] = new(new(Values: "a")),
        ["command"] = new(Plain),
        ["builtin"] = new(Plain),
    };

    /// <summary>An interpreter's options, the way out for its inline code, and whether a name must stand in its quotes.</summary>
    private sealed record Interpreter(Grammar Grammar, string Way, bool Quoted = false);

    private static Interpreter? InterpreterOf(string name) =>
        PythonName.IsMatch(name) ? new(Python, CodeWay)
        : PerlName.IsMatch(name) ? new(Perl, CodeWay + " In Perl code a name must also stand inside quotes, since a bare one such as qx:id: runs a program.", true)
        : RubyName.IsMatch(name) ? new(Ruby, CodeWay)
        : NodeName.IsMatch(name) ? new(Node, CodeWay)
        : PhpName.IsMatch(name) ? new(Php, CodeWay)
        : LuaName.IsMatch(name) ? new(Lua, "Only plain names can go there: lua runs an argument after its code as a script.")
        : name == "osascript" ? new(Osascript, CodeWay)
        : name == "rscript" ? new(Rscript, "Pass the name as an argument after the code, and read it with commandArgs(trailingOnly = TRUE).")
        : name == "r" ? new(RLanguage, "Pass the name after --args, and read it with commandArgs(trailingOnly = TRUE).")
        : JuliaName.IsMatch(name) ? new(Julia, CodeWay)
        : null;

    private static void Read(List<Reading> found, string program, IReadOnlyList<string> words, int start, int end, bool shellMode, int depth)
    {
        if (start >= end) return;
        if (depth > 8)
        {
            // Past eight wrappers, the rest is read as one command line, which checks every word.
            found.Add(new(words[start], Kind.CommandLine, Range(start, end), true, PlainWay));
            return;
        }
        string path = program.Length > 0 ? program : words[start];
        // A program named by a placeholder is not known until it runs: no reader can be told.
        if (path.Contains('{')) return;
        string called = Path.GetFileName(path.TrimEnd('/', '\\'));
        if (called.Length == 0) return;
        string name = Normalize(called);
        int args = start + 1;
        if (ShellName.IsMatch(name))
        {
            var shell = ParseShell(name, words, args, end);
            if (shell.Code.Count > 0) found.Add(new(called, Kind.CommandLine, shell.Code.ToArray(), true, ShellWay(called, name, shellMode)));
            else if (shell.Script >= 0 && words[shell.Script].StartsWith("<(", StringComparison.Ordinal))
                found.Add(new(called, Kind.Program, [shell.Script], true, ProgramWay));
            return;
        }
        if (InterpreterOf(name) is { } interpreter)
        {
            var code = new List<int>();
            int first = Scan(words, args, end, interpreter.Grammar, code, null);
            if (code.Count > 0) found.Add(new(called, Kind.Code, code.Distinct().ToArray(), true, interpreter.Way, Quoted: interpreter.Quoted));
            else if (first < end && words[first].StartsWith("<(", StringComparison.Ordinal)) found.Add(new(called, Kind.Program, [first], true, ProgramWay));
            return;
        }
        if (AwkName.IsMatch(name)) { ReadAwk(found, called, words, args, end); return; }
        if (SedName.IsMatch(name)) { ReadSed(found, called, words, args, end); return; }
        if (MakeName.IsMatch(name)) { ReadMake(found, called, words, args, end); return; }
        if (Wrappers.TryGetValue(name, out var wrapper))
        {
            Read(found, "", words, Scan(words, args, end, wrapper.Grammar, null, null) + wrapper.Positionals, end, shellMode, depth + 1);
            return;
        }
        switch (name)
        {
            case "fish":
            {
                var code = new List<int>();
                Scan(words, args, end, Fish, code, null);
                if (code.Count > 0) found.Add(new(called, Kind.CommandLine, code.Distinct().ToArray(), true, ShellWay(called, name, shellMode)));
                return;
            }
            case "cmd":
                found.Add(new(called, Kind.CommandLine, Range(args, end), false, shellMode
                    ? "The line already runs through cmd.exe: write the command without \"cmd /c\"."
                    : "Write the command without \"cmd /c\" and tick \"Run through the shell\", which quotes names for cmd.exe."));
                return;
            case "powershell": case "pwsh": ReadPowerShell(found, called, name == "pwsh", words, args, end); return;
            case "wsl": ReadWsl(found, called, words, args, end, shellMode, depth); return;
            case "ssh": case "autossh": case "rsh": ReadRemote(found, called, name, words, args, end); return;
            case "busybox": Read(found, "", words, args, end, shellMode, depth + 1); return;
            case "env": ReadEnv(found, called, words, args, end, shellMode, depth); return;
            case "sudo": ReadSudo(found, called, words, args, end, shellMode, depth); return;
            case "su": case "runuser":
            {
                // su reads options anywhere, even after its user and "--" (its shell's arguments): every word is scanned.
                var code = new List<int>();
                for (int i = args; i < end; i++)
                {
                    if (words[i] == "--") continue;
                    if (OptionLike(words[i])) Scan(words, i, i + 2 <= end ? i + 2 : end, Su, code, null);
                }
                if (code.Count > 0) found.Add(new(called, Kind.CommandLine, code.Distinct().ToArray(), true, PlainWay));
                return;
            }
            case "script":
                if (OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD())
                    // BSD: script [options] [file [command …]] runs the command without a shell.
                    Read(found, "", words, Scan(words, args, end, ScriptBsd, null, null) + 1, end, shellMode, depth + 1);
                else
                {
                    var code = new List<int>();
                    Scan(words, args, end, ScriptLinux, code, null);
                    if (code.Count > 0) found.Add(new(called, Kind.CommandLine, code.Distinct().ToArray(), true, PlainWay));
                }
                return;
            case "flock":
            {
                // flock [options] file (-c command | command [arguments]).
                int command = Scan(words, args, end, Flock, null, null) + 1;
                if (command < end && words[command] is "-c" or "--command")
                {
                    if (command + 1 < end)
                        found.Add(new(called, Kind.CommandLine, [command + 1], true, "Give the command after the lock file without -c, so flock runs it without a shell."));
                }
                else Read(found, "", words, command, end, shellMode, depth + 1);
                return;
            }
            case "sg":
            {
                // sg [-] [group [-c] command]: the command is one line for /bin/sh.
                int i = args;
                if (i < end && words[i] == "-") i++;
                i++;
                if (i < end && words[i] == "-c") i++;
                if (i < end) found.Add(new(called, Kind.CommandLine, Range(i, end), true, PlainWay));
                return;
            }
            case "watch":
            {
                var seen = new HashSet<char>();
                int command = Scan(words, args, end, Watch, null, seen);
                if (command >= end) return;
                if (seen.Contains('x') || HasLong(Between(words, args, command), "--exec")) Read(found, "", words, command, end, shellMode, depth + 1);
                else found.Add(new(called, Kind.CommandLine, Range(command, end), true, "Run it with watch -x, which runs the command without a shell."));
                return;
            }
            case "find":
                for (int i = args; i < end; i++)
                {
                    if (words[i] is not ("-exec" or "-execdir" or "-ok" or "-okdir")) continue;
                    int stop = i + 1;
                    while (stop < end && !(words[stop] is ";" or "\\;" || words[stop] == "+" && words[stop - 1] == "{}")) stop++;
                    Read(found, "", words, i + 1, stop, shellMode, depth + 1);
                    i = stop;
                }
                return;
            case "parallel": case "sem":
            {
                // GNU parallel joins its command into one line for a shell, and quotes the arguments after ::: itself.
                int stop = args;
                while (stop < end && words[stop] is not (":::" or "::::" or ":::+" or "::::+")) stop++;
                found.Add(new(called, Kind.CommandLine, Range(args, stop), true, "Put names after :::, where parallel quotes them."));
                return;
            }
            case "docker": case "podman": case "nerdctl":
            {
                int at = Scan(words, args, end, DockerGlobal, null, null);
                if (at < end && words[at] == "container") at++;
                if (at >= end || words[at] != "exec") return;
                var seen = new HashSet<char>();
                int container = Scan(words, at + 1, end, DockerExec, null, seen);
                // podman exec -l (--latest) takes no container word.
                bool latest = seen.Contains('l') || HasLong(Between(words, at + 1, container), "--latest");
                Read(found, "", words, latest ? container : container + 1, end, shellMode, depth + 1);
                return;
            }
            case "kubectl": case "oc":
            {
                bool exec = false;
                for (int i = args; i < end; i++)
                {
                    if (words[i] == "exec") exec = true;
                    else if (exec && words[i] == "--")
                    {
                        Read(found, "", words, i + 1, end, shellMode, depth + 1);
                        return;
                    }
                }
                return;
            }
            case "runas":
            {
                // runas [/options] /user:name "program arguments": the program string is one command line.
                int i = args;
                while (i < end && words[i].StartsWith('/')) i++;
                if (i < end) found.Add(new(called, Kind.CommandLine, [i], false, PlainWay));
                return;
            }
            case "deno":
                if (args < end && words[args] == "eval" && Scan(words, args + 1, end, Deno, null, null) is var operand && operand < end)
                    found.Add(new(called, Kind.Code, [operand], true, PlainWay));
                return;
            case "eval":
                found.Add(new(called, Kind.CommandLine, Range(args, end), true, "Write the command without eval."));
                return;
            case "trap":
            {
                int action = Scan(words, args, end, Plain, null, null);
                if (action < end) found.Add(new(called, Kind.CommandLine, [action], true, PlainWay));
                return;
            }
            case "call":
                found.Add(new(called, Kind.CommandLine, Range(args, end), false, "Write the command without call."));
                return;
            case "start":
            {
                // start ["title"] [/options] program [arguments]: once quotes are gone, a title and a program look alike, so
                // the first two words after the options are each read as the program.
                int candidates = 0;
                for (int i = args; i < end && candidates < 2; i++)
                {
                    if (words[i].StartsWith('/'))
                    {
                        if (words[i].ToLowerInvariant() is "/d" or "/node" or "/affinity" or "/machine") i++;
                        continue;
                    }
                    candidates++;
                    Read(found, "", words, i, end, shellMode, depth + 1);
                }
                return;
            }
        }
    }

    /// <summary>A POSIX shell's -c code words (both readings), its script operand (or -1), and whether -s was given.</summary>
    private sealed record ShellParse(SortedSet<int> Code, int Script, bool Stdin);

    /// <summary>
    /// sh [options] [-c code [$0 [$1 …]] | -s [args] | script [args]]. Two readings are taken and their code words joined
    /// (review round 5): bash and dash give -o and -O the next word and read on in the cluster (-oc pipefail code); zsh and
    /// ksh give -o the rest of its word. A lone - or + ends the options. csh and tcsh take the word right after -c as the
    /// code, whatever it is, so that word is code too. WSL's bash.exe skips a leading ~.
    /// </summary>
    private static ShellParse ParseShell(string name, IReadOnlyList<string> words, int args, int end)
    {
        if (OperatingSystem.IsWindows() && name == "bash" && args < end && words[args] == "~") args++;
        var code = new SortedSet<int>();
        int script = -1;
        bool stdin = false;
        foreach (bool zsh in new[] { false, true })
        {
            int i = args, codeAfter = -1;
            bool sawC = false;
            while (i < end)
            {
                string w = words[i];
                if (w is "--" or "-" or "+")
                {
                    i++;
                    break;
                }
                if (w.StartsWith("--", StringComparison.Ordinal))
                {
                    i += w is "--rcfile" or "--init-file" && i + 1 < end ? 2 : 1;
                    continue;
                }
                if (w.Length < 2 || w[0] is not ('-' or '+')) break;
                int values = 0;
                bool clusterC = false;
                for (int k = 1; k < w.Length; k++)
                {
                    char c = w[k];
                    if (c == 'c') clusterC = true;
                    else if (c == 's') stdin = true;
                    else if (c is 'o' or 'O')
                    {
                        if (zsh && c == 'o')
                        {
                            if (k + 1 == w.Length) values++;
                            break;
                        }
                        values++;
                    }
                }
                int next = Math.Min(end, i + 1 + values);
                if (clusterC)
                {
                    sawC = true;
                    if (codeAfter < 0) codeAfter = next;
                }
                i = next;
            }
            if (sawC)
            {
                if (i < end) code.Add(i);
                if (codeAfter >= 0 && codeAfter < end) code.Add(codeAfter);
            }
            else if (script < 0 && i < end) script = i;
        }
        return new(code, code.Count > 0 ? -1 : script, stdin);
    }

    /// <summary>A shell's -c code: arguments after it reach the code as $0, $1 …. Shell mode runs /bin/sh, which reads only
    /// POSIX sh code (dash on Debian and Ubuntu), so it is a way out for sh's code only, and never on Windows, where it
    /// means cmd.exe.</summary>
    private static string ShellWay(string called, string name, bool shellMode)
    {
        const string arguments = "Pass names as arguments after the code instead";
        if (OperatingSystem.IsWindows() || name is not ("sh" or "dash" or "ash" or "posh")) return arguments + ".";
        return shellMode
            ? $"{arguments}, or write the command without \"{called} -c\"."
            : $"{arguments}, or write the command without \"{called} -c\" and tick \"Run through the shell\", which quotes names for /bin/sh.";
    }

    /// <summary>Whether <paramref name="word"/> starts a PowerShell parameter: a dash, the en dash, the em dash or the
    /// horizontal bar, which PowerShell reads as dashes (review round 5), or on Windows a slash.</summary>
    private static bool PowerShellParameterStart(string word) =>
        word.Length > 1 && (word[0] is '-' || word[0] == (char)0x2013 || word[0] == (char)0x2014 || word[0] == (char)0x2015
            || OperatingSystem.IsWindows() && word[0] == '/');

    private static string PowerShellKey(string word) =>
        word.TrimStart('-', '/', (char)0x2013, (char)0x2014, (char)0x2015).ToLowerInvariant();

    /// <summary>
    /// Windows PowerShell and pwsh, by their own parameter rules: a parameter may be shortened to any prefix at least as
    /// long as its shortest form (-c, -f, -e, -ex), matched in pwsh's order. Windows PowerShell runs its first other word
    /// and the rest as -Command; pwsh runs it as -File's script, whose arguments are passed as they are. A parameter it
    /// does not know is read as the start of the command, which checks more words, never fewer.
    /// </summary>
    private static void ReadPowerShell(List<Reading> found, string called, bool core, IReadOnlyList<string> words, int i, int end)
    {
        while (i < end)
        {
            string w = words[i];
            if (!PowerShellParameterStart(w))
            {
                if (!core) found.Add(new(called, Kind.CommandLine, Range(i, end), false, PowerShellWay));
                return;
            }
            switch (PowerShellParameter(PowerShellKey(w)))
            {
                case 'F':
                    i++;
                    continue;
                case 'V':
                    i += 2;
                    continue;
                case 'f':
                    return;
                case 'e':
                    if (i + 1 < end) found.Add(new(called, Kind.CommandLine, [i + 1], false, PowerShellWay));
                    i += 2;
                    continue;
                case 'a':
                    // -CommandWithArgs: its code; the words after it reach the code as $args.
                    if (i + 1 < end) found.Add(new(called, Kind.CommandLine, [i + 1], false, PowerShellWay));
                    return;
                case 'c':
                    found.Add(new(called, Kind.CommandLine, Range(i + 1, end), false, PowerShellWay));
                    return;
                default:
                    found.Add(new(called, Kind.CommandLine, Range(i, end), false, PowerShellWay));
                    return;
            }
        }
    }

    /// <summary>What a PowerShell parameter is: F a flag, V one with a value, f -File, e -EncodedCommand,
    /// a -CommandWithArgs, c -Command, u one it does not know.</summary>
    private static char PowerShellParameter(string key)
    {
        static bool Is(string key, string name, string shortest) => key.Length >= shortest.Length && name.StartsWith(key, StringComparison.Ordinal);
        if (Is(key, "help", "h") || key == "?") return 'F';
        if (Is(key, "login", "l") || Is(key, "noexit", "noe") || Is(key, "noprofile", "nop") || Is(key, "nologo", "nol")
            || Is(key, "noninteractive", "noni") || Is(key, "socketservermode", "so") || Is(key, "servermode", "s")
            || Is(key, "namedpipeservermode", "nam") || Is(key, "sshservermode", "sshs") || key == "noprofileloadtime"
            || Is(key, "interactive", "i")) return 'F';
        if (key == "configurationfile" || Is(key, "configurationname", "config") || Is(key, "custompipename", "cus")) return 'V';
        if (key is "commandwithargs" or "cwa") return 'a';
        if (Is(key, "command", "c")) return 'c';
        if (Is(key, "windowstyle", "w")) return 'V';
        if (Is(key, "file", "f")) return 'f';
        if (Is(key, "executionpolicy", "ex") || key == "ep") return 'V';
        if (Is(key, "encodedcommand", "e") || key == "ec") return 'e';
        if (Is(key, "encodedarguments", "encodeda") || key == "ea") return 'V';
        if (Is(key, "settingsfile", "settings")) return 'V';
        if (key is "sta" or "mta") return 'F';
        if (Is(key, "inputformat", "in") || key == "if" || Is(key, "outputformat", "o") || key == "of") return 'V';
        if (Is(key, "workingdirectory", "wo") || key == "wd" || Is(key, "version", "v") || Is(key, "psconsolefile", "psc")) return 'V';
        return 'u';
    }

    /// <summary>Whether PowerShell reads its commands from standard input: -Command - or -File -, or nothing to run.</summary>
    private static bool PowerShellReadsInput(bool core, IReadOnlyList<string> words, int i, int end)
    {
        while (i < end)
        {
            string w = words[i];
            if (!PowerShellParameterStart(w)) return core && w == "-";
            switch (PowerShellParameter(PowerShellKey(w)))
            {
                case 'F':
                    i++;
                    continue;
                case 'V': case 'e':
                    i += 2;
                    continue;
                case 'c': case 'f':
                    return i + 1 < end && words[i + 1] == "-";
                default:
                    return false;
            }
        }
        return true;
    }

    /// <summary>wsl [options] command…: the default shell runs the command line; with --exec (or --shell-type none) the
    /// program runs without one, and is read in turn. Its management options run no command.</summary>
    private static void ReadWsl(List<Reading> found, string called, IReadOnlyList<string> words, int i, int end, bool shellMode, int depth)
    {
        const string way = "Run it with \"wsl --exec\", which passes names to the program as they are.";
        while (i < end)
        {
            string w = words[i];
            switch (w)
            {
                case "-e": case "--exec":
                    Read(found, "", words, i + 1, end, shellMode, depth + 1);
                    return;
                case "--":
                    if (i + 1 < end) found.Add(new(called, Kind.CommandLine, Range(i + 1, end), true, way));
                    return;
                case "--shell-type":
                    if (i + 1 < end && words[i + 1].Equals("none", StringComparison.OrdinalIgnoreCase))
                    {
                        Read(found, "", words, i + 2, end, shellMode, depth + 1);
                        return;
                    }
                    i += 2;
                    continue;
                case "-d": case "--distribution": case "--distribution-id": case "-u": case "--user": case "--cd":
                    i += 2;
                    continue;
                case "--system":
                    i++;
                    continue;
            }
            if (w.StartsWith("--", StringComparison.Ordinal) || w is "-l" or "-s" or "-t" or "-v") return;
            if (w.Length > 1 && w[0] == '-')
            {
                i++;
                continue;
            }
            found.Add(new(called, Kind.CommandLine, Range(i, end), true, way));
            return;
        }
    }

    /// <summary>ssh [options] destination [command …]: the command's words reach the remote shell as one line. Options that
    /// name a command (-o ProxyCommand=…, LocalCommand, RemoteCommand) are command lines too.</summary>
    private static void ReadRemote(List<Reading> found, string called, string name, IReadOnlyList<string> words, int args, int end)
    {
        int destination = Scan(words, args, end, RemoteGrammar(name), null, null);
        var options = new List<int>();
        for (int i = args; i < Math.Min(destination, end); i++)
            if (words[i].Contains("command", StringComparison.OrdinalIgnoreCase)) options.Add(i);
        if (options.Count > 0) found.Add(new(called, Kind.CommandLine, options, true, PlainWay));
        if (destination + 1 < end) found.Add(new(called, Kind.Remote, Range(destination + 1, end), true, RemoteWay));
    }

    private static Grammar RemoteGrammar(string name) => name == "rsh" ? Rsh : name == "autossh" ? Autossh : Ssh;

    /// <summary>
    /// env [options] [-S string] [NAME=value …] [command …]: -S splits its string into words, which run with the words
    /// after it, so the string takes only plain names. GNU env reads that string again as its own arguments, options
    /// included (env -S "-i sh -c"), so the words it makes are read as env's (review round 5).
    /// </summary>
    private static void ReadEnv(List<Reading> found, string called, IReadOnlyList<string> words, int i, int end, bool shellMode, int depth)
    {
        while (true)
        {
            var code = new List<int>();
            var text = new List<string>();
            i = Scan(words, i, end, Env, code, null, text);
            if (code.Count > 0)
            {
                int at = code[0];
                found.Add(new(called, Kind.CommandLine, [at], true, "Pass names as arguments of their own, after the -S string."));
                var synthetic = new List<string>(SplitWords(text[0]));
                var map = Enumerable.Repeat(at, synthetic.Count).ToList();
                for (int j = at + 1; j < end; j++)
                {
                    synthetic.Add(words[j]);
                    map.Add(j);
                }
                var inner = new List<Reading>();
                ReadEnv(inner, called, synthetic, 0, synthetic.Count, shellMode, depth + 1);
                foreach (var reading in inner) found.Add(reading with { Words = reading.Words.Select(w => map[w]).Distinct().ToArray() });
                return;
            }
            // A bare "-" is -i.
            if (i < end && words[i] == "-")
            {
                i++;
                continue;
            }
            break;
        }
        while (i < end && Assignment.IsMatch(words[i])) i++;
        Read(found, "", words, i, end, shellMode, depth + 1);
    }

    /// <summary>sudo [options] [NAME=value …] command …: with -s or -i the command's words run through a shell, which
    /// expands $ in them; with -e they are files to edit.</summary>
    private static void ReadSudo(List<Reading> found, string called, IReadOnlyList<string> words, int args, int end, bool shellMode, int depth)
    {
        var seen = new HashSet<char>();
        int i = Scan(words, args, end, Sudo, null, seen);
        var options = Between(words, args, i);
        if (seen.Contains('e') || HasLong(options, "--edit")) return;
        while (i < end && Assignment.IsMatch(words[i])) i++;
        if (i >= end) return;
        if (seen.Contains('s') || seen.Contains('i') || HasLong(options, "--shell") || HasLong(options, "--login"))
            found.Add(new(called, Kind.CommandLine, Range(i, end), true, "Run the command without -s or -i, so sudo runs it without a shell."));
        else Read(found, "", words, i, end, shellMode, depth + 1);
    }

    /// <summary>
    /// awk [options] [program | -f file | -e program] [operands]: the program is the first operand unless -f, -E, -e,
    /// --source or -W source= gives it (gawk reads -W name=value as --name=value). The way out is ARGV, not -v, which
    /// reads backslashes in the value as escapes.
    /// </summary>
    private static void ReadAwk(List<Reading> found, string called, IReadOnlyList<string> words, int args, int end)
    {
        var code = new List<int>();
        var seen = new HashSet<char>();
        int first = Scan(words, args, end, Awk, code, seen);
        bool fromFile = seen.Contains('f') || seen.Contains('E')
            || Between(words, args, first).Any(w => w.StartsWith("--", StringComparison.Ordinal) && (Prefix(w, "--file") || Prefix(w, "--exec")));
        for (int i = args; i < first; i++)
        {
            string w = words[i];
            int at = w == "-W" ? i + 1 : w.StartsWith("-W", StringComparison.Ordinal) ? i : -1;
            if (at < 0 || at >= end) continue;
            string value = at == i ? w[2..] : words[at];
            string key = value.Split('=')[0];
            if (key.Length >= 2 && "source".StartsWith(key, StringComparison.Ordinal)) code.Add(at);
            else if (key.Length >= 2 && ("exec".StartsWith(key, StringComparison.Ordinal) || "file".StartsWith(key, StringComparison.Ordinal))) fromFile = true;
        }
        if (!fromFile && code.Count == 0 && first < end) code.Add(first);
        if (code.Count > 0)
            found.Add(new(called, Kind.Code, code.Distinct().ToArray(), true,
                "Pass the name as an operand and take it from ARGV in the program, as in BEGIN { f = ARGV[1]; delete ARGV[1] }."));
    }

    /// <summary>
    /// sed [options] [script | -e script | -f file] [files]: the script is the first operand unless -e or -f gives it. GNU
    /// sed reads options after operands as well (sed file -e script), so every word up to "--" is scanned. GNU sed takes
    /// -i's suffix in the same word; BSD sed (macOS) takes the next word, which GNU sed installed as sed would read as the
    /// script, so on macOS that word is read as code too. A '/' would end the s command's parts.
    /// </summary>
    private static void ReadSed(List<Reading> found, string called, IReadOnlyList<string> words, int args, int end)
    {
        bool bsd = OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD();
        var code = new List<int>();
        // Whether -e or -f gives the script; a word read as code only because it follows BSD's -i does not (the final check
        // on macOS: "sed -i s/…/ {file}" then read the item's path as BSD sed's script, unchecked).
        bool scriptGiven = false;
        int firstOperand = -1;
        for (int i = args; i < end; i++)
        {
            string w = words[i];
            if (w == "--")
            {
                if (firstOperand < 0 && i + 1 < end) firstOperand = i + 1;
                break;
            }
            if (w.StartsWith("--", StringComparison.Ordinal))
            {
                int eq = w.IndexOf('=');
                string key = eq < 0 ? w : w[..eq];
                if (Prefix(key, "--expression"))
                {
                    scriptGiven = true;
                    if (eq >= 0) code.Add(i);
                    else if (i + 1 < end) code.Add(++i);
                }
                else if (Prefix(key, "--file"))
                {
                    scriptGiven = true;
                    if (eq < 0) i++;
                }
                else if (Prefix(key, "--line-length") && eq < 0) i++;
                continue;
            }
            if (w.Length < 2 || w[0] != '-')
            {
                if (firstOperand < 0) firstOperand = i;
                continue;
            }
            for (int k = 1; k < w.Length; k++)
            {
                char c = w[k];
                bool attached = k + 1 < w.Length;
                if (c == 'e')
                {
                    scriptGiven = true;
                    if (attached) code.Add(i);
                    else if (i + 1 < end) code.Add(++i);
                    break;
                }
                if (c is 'f' or 'l' || bsd && c is 'i' or 'I')
                {
                    if (c == 'f') scriptGiven = true;
                    if (!attached && i + 1 < end)
                    {
                        // BSD's suffix word, which GNU sed reads as the script: read as code too.
                        if (c is 'i' or 'I') code.Add(i + 1);
                        i++;
                    }
                    break;
                }
                if (c == 'i') break;
            }
        }
        if (!scriptGiven && firstOperand >= 0) code.Add(firstOperand);
        if (code.Count > 0) found.Add(new(called, Kind.Code, code.Distinct().ToArray(), true, "Only plain names can go into a sed script.", "/"));
    }

    /// <summary>make [options] [NAME=value …] [targets]: an operand with '=' is a variable assignment, whose value make
    /// expands where it is used, so '$' in it runs make functions such as $(shell …); that holds for an operand that a
    /// name makes an assignment of, too ("make {name}" with CFLAGS=$(shell …)). --eval's text is makefile code.</summary>
    private static void ReadMake(List<Reading> found, string called, IReadOnlyList<string> words, int args, int end)
    {
        var code = new List<int>();
        var operands = new List<int>();
        for (int i = args; i < end; i++)
        {
            string w = words[i];
            if (w == "--")
            {
                for (i++; i < end; i++) operands.Add(i);
                break;
            }
            if (!OptionLike(w))
            {
                operands.Add(i);
                continue;
            }
            if (w is "-j" or "-l" && i + 1 < end && words[i + 1].Length > 0 && words[i + 1].All(c => char.IsAsciiDigit(c) || c == '.'))
            {
                i++;
                continue;
            }
            int scanned = Scan(words, i, Math.Min(end, i + 2), Make, code, null);
            i = Math.Max(i, scanned - 1);
        }
        if (operands.Count > 0) found.Add(new(called, Kind.Make, operands, false, "Names with '$' cannot go into a make variable."));
        if (code.Count > 0) found.Add(new(called, Kind.Code, code.Distinct().ToArray(), true, "Only plain names can go into make's --eval text."));
    }

    /// <summary>
    /// Reads options from <paramref name="i"/> to the first operand, and returns its index (or <paramref name="end"/>).
    /// Words that hold code go to <paramref name="code"/> (and their code to <paramref name="codeText"/>); each option
    /// letter met goes to <paramref name="seen"/>. Long options are matched as getopt_long matches them: exactly, or by
    /// any prefix, a prefix of a code option counting as that option. Where the grammar knows its flags, an option it does
    /// not know may have taken the next word: where a code option follows, that word is skipped and scanning goes on.
    /// </summary>
    private static int Scan(IReadOnlyList<string> words, int i, int end, Grammar g, List<int>? code, HashSet<char>? seen,
        List<string>? codeText = null)
    {
        bool maybeValue = false;
        int firstOperand = -1;
        while (i < end)
        {
            string w = words[i];
            if (w == "--" || Has(g.EndLong, w)) return firstOperand >= 0 ? firstOperand : i + 1;
            bool plus = g.Plus && w.Length > 1 && w[0] == '+';
            if (!plus && (w.Length < 2 || w[0] != '-'))
            {
                if (g.Permute)
                {
                    if (firstOperand < 0) firstOperand = i;
                    i++;
                    continue;
                }
                if (maybeValue && LaterCodeOption(words, i + 1, end, g))
                {
                    maybeValue = false;
                    i++;
                    continue;
                }
                return i;
            }
            maybeValue = false;
            if (!plus && w[1] == '-')
            {
                int eq = w.IndexOf('=');
                string key = eq < 0 ? w : w[..eq];
                bool next = eq < 0 && i + 1 < end;
                switch (LongKind(g, key))
                {
                    case 'c':
                        if (eq >= 0)
                        {
                            code?.Add(i);
                            codeText?.Add(w[(eq + 1)..]);
                        }
                        else if (next)
                        {
                            i++;
                            code?.Add(i);
                            codeText?.Add(words[i]);
                        }
                        i++;
                        if (g.CodeEnds) return firstOperand >= 0 ? firstOperand : i;
                        continue;
                    case 'v':
                        i += next && !OptionLike(words[i + 1]) ? 2 : 1;
                        continue;
                    case 'f':
                        i++;
                        continue;
                    default:
                        maybeValue = eq < 0 && g.Flags is not null;
                        i++;
                        continue;
                }
            }
            int after = i + 1;
            for (int k = 1; k < w.Length; k++)
            {
                char c = w[k];
                seen?.Add(c);
                bool attached = k + 1 < w.Length && !g.NoAttached;
                if (g.Code.Contains(c))
                {
                    if (attached)
                    {
                        code?.Add(i);
                        codeText?.Add(w[(k + 1)..]);
                    }
                    else if (i + 1 < end && after < i + 2)
                    {
                        code?.Add(i + 1);
                        codeText?.Add(words[i + 1]);
                        after = i + 2;
                    }
                    if (g.CodeEnds) return firstOperand >= 0 ? firstOperand : after;
                    if (g.NoAttached) continue;
                    break;
                }
                if (g.RestCode.Contains(c))
                {
                    if (k + 1 < w.Length)
                    {
                        code?.Add(i);
                        codeText?.Add(w[(k + 1)..]);
                    }
                    break;
                }
                if (g.Stop.Contains(c)) return firstOperand >= 0 ? firstOperand : attached || i + 1 >= end ? i + 1 : i + 2;
                if (g.Values.Contains(c))
                {
                    if (!attached && i + 1 < end && !OptionLike(words[i + 1])) after = Math.Max(after, i + 2);
                    if (g.NoAttached) continue;
                    break;
                }
                if (g.Rest.Contains(c)) break;
                if (g.Digits.Contains(c))
                {
                    if (c == '0' && k + 1 < w.Length && w[k + 1] is 'x' or 'X')
                        for (k++; k + 1 < w.Length && char.IsAsciiHexDigit(w[k + 1]); k++) { }
                    else
                        while (k + 1 < w.Length && w[k + 1] is >= '0' and <= '7') k++;
                    continue;
                }
                if (g.Flags is not null && !g.Flags.Contains(c) && k + 1 == w.Length) maybeValue = true;
            }
            i = after;
        }
        return firstOperand >= 0 ? firstOperand : i;
    }

    /// <summary>What a long option is to <paramref name="g"/>: c code, v value, f flag, u unknown. An exact name wins;
    /// otherwise a prefix of a code option counts as code, then of a value option, then of a flag (getopt_long).</summary>
    private static char LongKind(Grammar g, string key)
    {
        if (Has(g.CodeLong, key)) return 'c';
        if (Has(g.ValueLong, key)) return 'v';
        if (Has(g.LongFlags, key) || g.FlagPrefixes?.Any(prefix => key.StartsWith(prefix, StringComparison.Ordinal)) == true) return 'f';
        if (key.Length >= 3)
        {
            if (g.CodeLong?.Any(name => name.StartsWith(key, StringComparison.Ordinal)) == true) return 'c';
            if (g.ValueLong?.Any(name => name.StartsWith(key, StringComparison.Ordinal)) == true) return 'v';
            if (g.LongFlags?.Any(name => name.StartsWith(key, StringComparison.Ordinal)) == true) return 'f';
        }
        return 'u';
    }

    /// <summary>Whether a code option of <paramref name="g"/> comes later, before "--".</summary>
    private static bool LaterCodeOption(IReadOnlyList<string> words, int from, int end, Grammar g)
    {
        string letters = g.Code + g.RestCode;
        for (int i = from; i < end; i++)
        {
            string w = words[i];
            if (w == "--") return false;
            if (w.StartsWith("--", StringComparison.Ordinal))
            {
                int eq = w.IndexOf('=');
                if (LongKind(g, eq < 0 ? w : w[..eq]) == 'c') return true;
            }
            else if (w.Length > 1 && w[0] == '-' && letters.Length > 0 && w.AsSpan(1).IndexOfAny(letters) >= 0) return true;
        }
        return false;
    }

    /// <summary>
    /// The program of this command that runs its standard input as code, or null: a shell without -c (or with -s, or
    /// "-" or /dev/stdin as its script), an interpreter given neither code nor a script, cmd without /c or /k, PowerShell
    /// with -Command - or -File - or nothing to run, awk or sed with -f -, and ssh without a remote command, or with one
    /// that does (review round 5: "echo {name} | sh" ran the name).
    /// </summary>
    internal static string? StdinCodeReader(IReadOnlyList<string> words) => StdinReader(words, 0, 0);

    private static string? StdinReader(IReadOnlyList<string> words, int start, int depth)
    {
        int end = words.Count;
        if (start >= end || depth > 8) return null;
        string path = words[start];
        if (path.Contains('{')) return null;
        string called = Path.GetFileName(path.TrimEnd('/', '\\'));
        if (called.Length == 0) return null;
        string name = Normalize(called);
        int args = start + 1;
        static bool FromInput(IReadOnlyList<string> w, int at) => at >= w.Count || w[at] is "-" or "/dev/stdin" or "/dev/fd/0";
        if (ShellName.IsMatch(name))
        {
            var shell = ParseShell(name, words, args, end);
            return shell.Code.Count == 0 && (shell.Stdin || FromInput(words, shell.Script < 0 ? end : shell.Script)) ? called : null;
        }
        if (name == "fish")
        {
            var code = new List<int>();
            int first = Scan(words, args, end, Fish, code, null);
            return code.Count == 0 && FromInput(words, first) ? called : null;
        }
        if (InterpreterOf(name) is { } interpreter)
        {
            var code = new List<int>();
            int first = Scan(words, args, end, interpreter.Grammar, code, null);
            return code.Count == 0 && FromInput(words, first) ? called : null;
        }
        if (AwkName.IsMatch(name) || SedName.IsMatch(name))
        {
            for (int i = args; i + 1 < end; i++)
                if (words[i] == "-f" && FromInput(words, i + 1)) return called;
            return Between(words, args, end).Any(w => w is "-f-" or "-f/dev/stdin" or "--file=-" or "--file=/dev/stdin") ? called : null;
        }
        if (name == "xargs") return null;
        if (Wrappers.TryGetValue(name, out var wrapper))
            return StdinReader(words, Scan(words, args, end, wrapper.Grammar, null, null) + wrapper.Positionals, depth + 1);
        switch (name)
        {
            case "cmd":
                return Between(words, args, end).Any(w => w.Length >= 2 && w[0] == '/' && char.ToLowerInvariant(w[1]) is 'c' or 'k') ? null : called;
            case "powershell": case "pwsh":
                return PowerShellReadsInput(name == "pwsh", words, args, end) ? called : null;
            case "ssh": case "autossh": case "rsh":
            {
                int destination = Scan(words, args, end, RemoteGrammar(name), null, null);
                if (destination + 1 >= end) return called;
                return StdinReader(words, destination + 1, depth + 1) is { } remote ? $"{called} … {remote}" : null;
            }
            case "busybox":
                return StdinReader(words, args, depth + 1);
            case "env":
            {
                int i = Scan(words, args, end, Env, null, null);
                while (i < end && (words[i] == "-" || Assignment.IsMatch(words[i]))) i++;
                return StdinReader(words, i, depth + 1);
            }
            case "sudo":
            {
                var seen = new HashSet<char>();
                int i = Scan(words, args, end, Sudo, null, seen);
                while (i < end && Assignment.IsMatch(words[i])) i++;
                if (i >= end) return seen.Contains('s') || seen.Contains('i') ? called : null;
                return StdinReader(words, i, depth + 1);
            }
        }
        return null;
    }

    /// <summary>The xargs of this command that splits names it reads from its input at blanks and quotes and reads
    /// backslashes as escapes (no -0, -d or -a), or null.</summary>
    internal static string? SplitsInput(IReadOnlyList<string> words) => Splitter(words, 0, 0);

    private static string? Splitter(IReadOnlyList<string> words, int start, int depth)
    {
        int end = words.Count;
        if (start >= end || depth > 8 || words[start].Contains('{')) return null;
        string called = Path.GetFileName(words[start].TrimEnd('/', '\\'));
        string name = Normalize(called);
        int args = start + 1;
        if (name == "xargs")
        {
            var seen = new HashSet<char>();
            int command = Scan(words, args, end, Wrappers["xargs"].Grammar, null, seen);
            var options = Between(words, args, command);
            bool separate = seen.Contains('0') || seen.Contains('d') || seen.Contains('a')
                || HasLong(options, "--null") || HasLong(options, "--delimiter") || HasLong(options, "--arg-file");
            return separate ? null : called;
        }
        if (Wrappers.TryGetValue(name, out var wrapper))
            return Splitter(words, Scan(words, args, end, wrapper.Grammar, null, null) + wrapper.Positionals, depth + 1);
        return null;
    }

    /// <summary>
    /// The commands of a line for /bin/sh, each as its words with quotes removed, without its redirections, the
    /// assignments before it and the keywords that start it, and with what reaches its input from the line. A command
    /// starts at the line's start and after ; &amp; | &amp;&amp; || ( ) and line breaks, also inside a word ("cd .;ssh"),
    /// and inside $( ), backquotes, &lt;( ) and &gt;( ), also within ${ } and $(( )). bash and dash read &amp;&gt; and
    /// $'…' differently, so both readings are taken (review round 5). Placeholders stay as written.
    /// </summary>
    internal static List<ShellCommand> PosixCommands(string line)
    {
        var commands = new List<ShellCommand>();
        foreach (bool bash in new[] { true, false })
        {
            int i = 0;
            new PosixParser(line, bash, commands).Parse(ref i, '\0');
        }
        return commands;
    }

    private static readonly HashSet<string> PosixKeywords = new(StringComparer.Ordinal)
    {
        "if", "then", "else", "elif", "fi", "do", "done", "while", "until", "!", "{", "}", "case", "esac", "for", "select", "in",
        "function", "coproc",
    };

    private sealed class PosixParser(string s, bool bash, List<ShellCommand> commands)
    {
        public void Parse(ref int i, char close)
        {
            var words = new List<string>();
            var feed = new List<string>();
            var word = new StringBuilder();
            bool inWord = false;
            // What the next word is: 0 a word of the command, 1 a redirection's target, 2 a here-string, 3 a here-document's
            // delimiter.
            int next = 0;
            string? heredoc = null;
            bool heredocTabs = false;
            void EndWord()
            {
                if (!inWord) return;
                string text = word.ToString();
                switch (next)
                {
                    case 0: words.Add(text); break;
                    case 2: feed.Add(text); break;
                    case 3: heredoc = text; break;
                }
                next = 0;
                word.Clear();
                inWord = false;
            }
            void EndCommand(bool pipe)
            {
                EndWord();
                next = 0;
                int start = 0;
                while (start < words.Count && (PosixKeywords.Contains(words[start]) || Assignment.IsMatch(words[start]))) start++;
                commands.Add(new ShellCommand(words.GetRange(start, words.Count - start), feed));
                var sent = pipe ? new List<string>(words.Concat(feed)) : [];
                words = [];
                feed = sent;
            }
            while (i < s.Length)
            {
                char c = s[i];
                if (c == close)
                {
                    i++;
                    break;
                }
                switch (c)
                {
                    case '\'':
                        for (i++; i < s.Length && s[i] != '\''; i++) word.Append(s[i]);
                        i++;
                        inWord = true;
                        continue;
                    case '"':
                        i++;
                        ReadDoubleQuoted(ref i, word);
                        inWord = true;
                        continue;
                    case '\\':
                        if (i + 1 < s.Length && s[i + 1] != '\n')
                        {
                            word.Append(s[i + 1]);
                            inWord = true;
                        }
                        i += 2;
                        continue;
                    case '`':
                        i++;
                        Parse(ref i, '`');
                        word.Append("``");
                        inWord = true;
                        continue;
                    case '$':
                        i++;
                        ReadDollar(ref i, word);
                        inWord = true;
                        continue;
                    case ' ': case '\t':
                        EndWord();
                        i++;
                        continue;
                    case '&' when bash && i + 1 < s.Length && s[i + 1] == '>':
                        // bash's &> and &>> redirect both outputs (dash reads & and then >): the word after is the target.
                        EndWord();
                        i += i + 2 < s.Length && s[i + 2] == '>' ? 3 : 2;
                        next = 1;
                        continue;
                    case '\n': case '\r':
                        EndCommand(false);
                        i++;
                        if (heredoc is not null)
                        {
                            // The here-document's lines, up to its delimiter, reach the command that wrote it.
                            var body = new StringBuilder();
                            while (i < s.Length)
                            {
                                int lineEnd = s.IndexOf('\n', i);
                                if (lineEnd < 0) lineEnd = s.Length;
                                string text = s[i..lineEnd].TrimEnd('\r');
                                i = Math.Min(s.Length, lineEnd + 1);
                                if ((heredocTabs ? text.TrimStart('\t') : text) == heredoc) break;
                                body.Append(text).Append('\n');
                            }
                            if (commands.Count > 0) commands[^1].Feed.Add(body.ToString());
                            heredoc = null;
                        }
                        continue;
                    case ';':
                        EndCommand(false);
                        for (i++; i < s.Length && s[i] is ';' or '&'; i++) { }
                        continue;
                    case '&':
                        EndCommand(false);
                        for (i++; i < s.Length && s[i] == '&'; i++) { }
                        continue;
                    case '|':
                        if (i + 1 < s.Length && s[i + 1] == '|')
                        {
                            EndCommand(false);
                            i += 2;
                        }
                        else
                        {
                            // A pipe (also bash's |&): the next command reads what this one prints.
                            EndCommand(true);
                            i += i + 1 < s.Length && s[i + 1] == '&' ? 2 : 1;
                        }
                        continue;
                    case '(':
                        EndCommand(false);
                        i++;
                        Parse(ref i, ')');
                        continue;
                    case ')':
                        EndCommand(false);
                        i++;
                        continue;
                    case '<' or '>' when i + 1 < s.Length && s[i + 1] == '(':
                    {
                        // <( ) and >( ): a command list inside a word, kept as written for a reader that runs it as a script.
                        int from = i;
                        i += 2;
                        Parse(ref i, ')');
                        word.Append(s, from, i - from);
                        inWord = true;
                        continue;
                    }
                    case '<': case '>':
                    {
                        // A redirection: digits just before it name a descriptor, and the word after it is its target, except
                        // after <&- and >&-, which close a descriptor. <<< gives a here-string, << a here-document.
                        if (inWord && word.Length > 0 && word.ToString().All(char.IsAsciiDigit))
                        {
                            word.Clear();
                            inWord = false;
                        }
                        else EndWord();
                        int from = i;
                        for (i++; i < s.Length && s[i] is '<' or '>' or '&' or '|' or '-'; i++) { }
                        string op = s[from..i];
                        if (op.StartsWith("<<<", StringComparison.Ordinal)) next = 2;
                        else if (op.StartsWith("<<", StringComparison.Ordinal))
                        {
                            next = 3;
                            heredocTabs = op.StartsWith("<<-", StringComparison.Ordinal);
                        }
                        else next = op.EndsWith("&-", StringComparison.Ordinal) ? 0 : 1;
                        continue;
                    }
                    case '#' when !inWord:
                        while (i < s.Length && s[i] != '\n') i++;
                        continue;
                    default:
                        word.Append(c);
                        inWord = true;
                        i++;
                        continue;
                }
            }
            EndCommand(false);
        }

        /// <summary>A double-quoted span, from after its opening quote to after its closing one: \ escapes $ ` " \ and a
        /// line break there, and $( ) and backquotes run commands of their own.</summary>
        private void ReadDoubleQuoted(ref int i, StringBuilder word)
        {
            while (i < s.Length && s[i] != '"')
            {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length && s[i + 1] is '$' or '`' or '"' or '\\' or '\n')
                {
                    if (s[i + 1] != '\n') word.Append(s[i + 1]);
                    i += 2;
                }
                else if (c == '$')
                {
                    i++;
                    ReadDollar(ref i, word);
                }
                else if (c == '`')
                {
                    i++;
                    Parse(ref i, '`');
                    word.Append("``");
                }
                else
                {
                    word.Append(c);
                    i++;
                }
            }
            i++;
        }

        /// <summary>What follows a $, from after it: $(( )) arithmetic and ${ } a parameter, each kept as written but read
        /// for the commands inside; $( ) commands; in bash, $'…' a quoted string with escapes (dash reads $ and a quoted
        /// string); or a plain $.</summary>
        private void ReadDollar(ref int i, StringBuilder word)
        {
            if (i + 1 < s.Length && s[i] == '(' && s[i + 1] == '(')
            {
                word.Append('$');
                ReadNested(ref i, '(', ')', word);
                return;
            }
            if (i < s.Length && s[i] == '(')
            {
                i++;
                Parse(ref i, ')');
                word.Append("$()");
                return;
            }
            if (i < s.Length && s[i] == '{')
            {
                word.Append('$');
                ReadNested(ref i, '{', '}', word);
                return;
            }
            if (bash && i < s.Length && s[i] == '\'')
            {
                for (i++; i < s.Length && s[i] != '\''; i++)
                {
                    if (s[i] == '\\' && i + 1 < s.Length) i++;
                    word.Append(s[i]);
                }
                i++;
                return;
            }
            word.Append('$');
        }

        /// <summary>A ${ } or $(( )) span from its opening character to after its matching close, kept as written; the
        /// $( ) and backquotes inside run commands of their own, and its quotes are skipped as quotes.</summary>
        private void ReadNested(ref int i, char open, char shut, StringBuilder word)
        {
            int depth = 0;
            while (i < s.Length)
            {
                char c = s[i];
                if (c == open)
                {
                    depth++;
                    word.Append(c);
                    i++;
                }
                else if (c == shut)
                {
                    word.Append(c);
                    i++;
                    if (--depth == 0) return;
                }
                else if (c == '\\' && i + 1 < s.Length)
                {
                    word.Append(c).Append(s[i + 1]);
                    i += 2;
                }
                else if (c == '\'')
                {
                    int from = i;
                    for (i++; i < s.Length && s[i] != '\''; i++) { }
                    i = Math.Min(s.Length, i + 1);
                    word.Append(s, from, i - from);
                }
                else if (c == '"')
                {
                    i++;
                    word.Append('"');
                    ReadDoubleQuoted(ref i, word);
                    word.Append('"');
                }
                else if (c == '$' && i + 1 < s.Length && s[i + 1] == '(' && !(i + 2 < s.Length && s[i + 2] == '('))
                {
                    i += 2;
                    Parse(ref i, ')');
                    word.Append("$()");
                }
                else if (c == '`')
                {
                    i++;
                    Parse(ref i, '`');
                    word.Append("``");
                }
                else
                {
                    word.Append(c);
                    i++;
                }
            }
        }
    }

    /// <summary>
    /// The commands of a line for cmd.exe, as <see cref="PosixCommands"/> gives them for /bin/sh: a command starts at the
    /// line's start and after &amp; &amp;&amp; | || ( ) and line breaks outside quotes; ^ escapes the next character; a
    /// redirection's target is not a word; a leading @, else and do are left out; a pipe sends a command's words to the
    /// next. After "if" the condition's end is not told by its words, so each later word is read as the start of the
    /// command it guards. for /f runs the text in ('…'), or in `…` with usebackq, as a command line (review round 5).
    /// </summary>
    internal static List<ShellCommand> CmdCommands(string line)
    {
        var commands = new List<ShellCommand>();
        var words = new List<string>();
        var feed = new List<string>();
        var word = new StringBuilder();
        bool inWord = false, quoted = false, dropNext = false;
        void EndWord()
        {
            if (!inWord) return;
            if (dropNext) dropNext = false;
            else words.Add(word.ToString());
            word.Clear();
            inWord = false;
        }
        void EndCommand(bool pipe)
        {
            EndWord();
            dropNext = false;
            if (words.Count > 0 && words[0].StartsWith('@')) words[0] = words[0][1..];
            // for /f's ('command') and `command`: the quotes around the line are not part of its words.
            if (words.Count > 0 && words[0].Length > 0 && words[0][0] is '\'' or '`')
            {
                char q = words[0][0];
                words[0] = words[0][1..];
                if (words[^1].EndsWith(q)) words[^1] = words[^1][..^1];
            }
            int start = 0;
            while (start < words.Count && (words[start].Length == 0 || words[start].Equals("else", StringComparison.OrdinalIgnoreCase)
                || words[start].Equals("do", StringComparison.OrdinalIgnoreCase))) start++;
            if (start < words.Count && words[start].Equals("if", StringComparison.OrdinalIgnoreCase))
                for (int at = start + 1; at < words.Count; at++) commands.Add(new ShellCommand(words.GetRange(at, words.Count - at), feed));
            else if (start < words.Count) commands.Add(new ShellCommand(words.GetRange(start, words.Count - start), feed));
            var sent = pipe ? new List<string>(words.Concat(feed)) : [];
            words = [];
            feed = sent;
        }
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quoted)
            {
                if (c == '"') quoted = false;
                else word.Append(c);
                continue;
            }
            switch (c)
            {
                case '"':
                    quoted = inWord = true;
                    break;
                case '^':
                    if (i + 1 < line.Length)
                    {
                        word.Append(line[++i]);
                        inWord = true;
                    }
                    break;
                case ' ': case '\t':
                    EndWord();
                    break;
                case '|':
                    if (i + 1 < line.Length && line[i + 1] == '|')
                    {
                        EndCommand(false);
                        i++;
                    }
                    else EndCommand(true);
                    break;
                case '\r': case '\n': case '&': case '(': case ')':
                    EndCommand(false);
                    break;
                case '<': case '>':
                    if (inWord && word.Length > 0 && word.ToString().All(char.IsAsciiDigit))
                    {
                        word.Clear();
                        inWord = false;
                    }
                    else EndWord();
                    while (i + 1 < line.Length && line[i + 1] is '>' or '&') i++;
                    dropNext = true;
                    break;
                default:
                    word.Append(c);
                    inWord = true;
                    break;
            }
        }
        EndCommand(false);
        return commands;
    }

    /// <summary>Splits env -S's string into words: whitespace separates; single and double quotes group; a backslash
    /// escapes the next character.</summary>
    private static List<string> SplitWords(string text)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        bool any = false;
        char quote = '\0';
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
                else if (c == '\\' && quote == '"' && i + 1 < text.Length) word.Append(text[++i]);
                else word.Append(c);
            }
            else if (c is '\'' or '"')
            {
                quote = c;
                any = true;
            }
            else if (c == '\\' && i + 1 < text.Length)
            {
                word.Append(text[++i]);
                any = true;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (any) words.Add(word.ToString());
                word.Clear();
                any = false;
            }
            else
            {
                word.Append(c);
                any = true;
            }
        }
        if (any) words.Add(word.ToString());
        return words;
    }

    private static string Normalize(string called)
    {
        string name = called.ToLowerInvariant();
        return name.EndsWith(".exe", StringComparison.Ordinal) || name.EndsWith(".com", StringComparison.Ordinal) ? name[..^4] : name;
    }

    private static bool OptionLike(string word) => word.Length > 1 && word[0] == '-';

    private static bool Has(string[]? list, string key) => list is not null && Array.IndexOf(list, key) >= 0;

    /// <summary>Whether <paramref name="word"/> is the long option <paramref name="name"/> or a prefix of it at least
    /// three characters long, as getopt_long matches it.</summary>
    private static bool Prefix(string word, string name)
    {
        string key = word.IndexOf('=') is var eq and >= 0 ? word[..eq] : word;
        return key == name || key.Length >= 3 && key.StartsWith("--", StringComparison.Ordinal) && name.StartsWith(key, StringComparison.Ordinal);
    }

    private static bool HasLong(IEnumerable<string> words, string name) => words.Any(word => Prefix(word, name));

    private static List<string> Between(IReadOnlyList<string> words, int from, int to)
    {
        var list = new List<string>();
        for (int i = from; i < Math.Min(to, words.Count); i++) list.Add(words[i]);
        return list;
    }

    private static int[] Range(int from, int to) => from >= to ? [] : Enumerable.Range(from, to - from).ToArray();
}
