using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using FileCat.Core.Tools;

namespace FileCat.Core.Tests;

public sealed class ApplyCommandTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly ProviderRegistry _providers = new();
    private readonly JobManager _jobs;

    public ApplyCommandTests()
    {
        _providers.Register(new LocalFileSystemProvider());
        _jobs = new JobManager(new PortableFileOperations(), _providers, Path.Combine(_dir.Path, "journal"));
    }

    public void Dispose() => _dir.Dispose();

    private ItemRef Item(string relative) => ItemRef.ForFileSystemPath(Path.Combine(_dir.Path, relative), EntryKind.File);

    private static string Resolve(string name) => name switch
    {
        "tool" => Path.Combine(Path.GetTempPath(), "tool.exe"),
        "run" => Path.Combine(Path.GetTempPath(), "run.cmd"),
        "cmd" => Path.Combine(Path.GetTempPath(), "cmd.exe"),
        _ => throw new ToolLaunchException($"The program \"{name}\" was not found on PATH."),
    };

    [Fact]
    public void A_batch_file_refuses_names_cmd_would_split_at_comma_semicolon_or_equals()
    {
        // cmd.exe splits a batch file's unquoted arguments at , ; = (BatBadBut), and .NET quotes only for spaces and '"'.
        foreach (string name in new[] { "a,b.txt", "x=1.csv", "c;d.txt" })
        {
            var row = Assert.Single(ApplyCommandPlanner.Plan(new ApplyCommandSpec("run {name}"), [Item(name)], null, Resolve));
            Assert.Contains("BatBadBut", row.Problem, StringComparison.Ordinal);
            Assert.Contains(name, row.Problem, StringComparison.Ordinal);
        }
        Assert.Null(Assert.Single(ApplyCommandPlanner.Plan(new ApplyCommandSpec("run {name}"), [Item("plain.txt")], null, Resolve)).Problem);
    }

    [Fact]
    public void A_shell_run_as_the_program_refuses_dash_led_names_and_backslashes_it_would_read_as_escapes()
    {
        static string Shell(string name) => name switch { "bash" => "/bin/bash", "wsl" => "/opt/wsl.exe", "cmd" => "/opt/cmd.exe", _ => throw new ToolLaunchException(name) };
        // "git checkout -f" would discard local changes: the shell splits its line again, so the name starts a word.
        var dash = Assert.Single(ApplyCommandPlanner.Plan(new ApplyCommandSpec("bash -c \"git checkout {name}\""), [Item("-f")], null, Shell));
        Assert.Contains("starts with '-'", dash.Problem, StringComparison.Ordinal);
        // bash and WSL read '\' as an escape ("C:\work\a.txt" would be "C:worka.txt"); cmd.exe does not.
        var path = ItemRef.ForFileSystemPath(@"C:\work\a.txt", EntryKind.File);
        foreach (string shell in new[] { "bash", "wsl" })
            Assert.Contains("escape character", Assert.Single(ApplyCommandPlanner.Plan(
                new ApplyCommandSpec(shell + " -c \"cat {file}\""), [path], null, Shell)).Problem, StringComparison.Ordinal);
        Assert.Null(Assert.Single(ApplyCommandPlanner.Plan(new ApplyCommandSpec("cmd /c type {file}"), [path], null, Shell)).Problem);
    }

    [Fact]
    public void A_shell_or_interpreter_behind_a_wrapper_or_ssh_refuses_names_it_would_read_as_code()
    {
        static string Program(string name) => name switch
        {
            "env" => "/usr/bin/env", "nice" => "/usr/bin/nice", "ssh" => "/usr/bin/ssh", "python" => "/usr/bin/python",
            "ffmpeg" => "/usr/bin/ffmpeg", _ => throw new ToolLaunchException(name),
        };
        string Problem(string template, string name) =>
            Assert.Single(ApplyCommandPlanner.Plan(new ApplyCommandSpec(template), [Item(name)], null, Program)).Problem ?? "";
        // The shell behind a wrapper, ssh's remote command line, and inline code read the name themselves (C2 review).
        Assert.Contains("starts with '-'", Problem("env bash -c \"git checkout {name}\"", "-f"), StringComparison.Ordinal);
        Assert.Contains("interpret special characters", Problem("nice bash -c \"cat {name}\"", "x;reboot.txt"), StringComparison.Ordinal);
        Assert.Contains("interpret special characters", Problem("ssh backup rm {name}", "x;reboot.txt"), StringComparison.Ordinal);
        Assert.Contains("interpret special characters", Problem("ssh backup \"cat {name}\"", "$(reboot).txt"), StringComparison.Ordinal);
        Assert.Contains("interpret special characters",
            Problem("python -c \"import os; os.remove('{name}')\"", "x'); os.system('calc') #.txt"), StringComparison.Ordinal);
        // A program that reads no code of its own takes any name as one argument.
        Assert.Equal("", Problem("ffmpeg -i {name} \"{stem} small.mp3\"", "my song.flac"));
    }

    [Fact]
    public void Only_the_words_a_reader_parses_as_code_take_only_plain_names()
    {
        static string Program(string name) => name switch
        {
            "python" => "/usr/bin/python", "perl" => "/usr/bin/perl", "node" => "/usr/bin/node", "grep" => "/usr/bin/grep",
            "zip" => "/usr/bin/zip", "env" => "/usr/bin/env", "timeout" => "/usr/bin/timeout", "su" => "/usr/bin/su",
            "watch" => "/usr/bin/watch", "ssh" => "/usr/bin/ssh", "awk" => "/usr/bin/awk", _ => throw new ToolLaunchException(name),
        };
        string Problem(string template, string path) => Assert.Single(ApplyCommandPlanner.Plan(new ApplyCommandSpec(template),
            [ItemRef.ForFileSystemPath(path, EntryKind.File)], null, Program)).Problem ?? "";
        // Review round 3: a script's arguments, and a word that merely names a reader, reach their programs as they are.
        foreach (string template in new[] { "python /opt/resize.py {file}", "perl tag.pl {file}", "node render.js {file}",
                     "grep -l python {file}", "zip node.zip {file}", "env LANG=C python /opt/resize.py {file}", "awk -f prog.awk {file}" })
        {
            Assert.Equal("", Problem(template, "/data/My Photos/photo 1.jpg"));
            Assert.Equal("", Problem(template, @"C:\data\photo.jpg"));
        }
        // What a reader parses as code or a command line still takes only plain names.
        Assert.Contains("interpret special characters", Problem("python -c \"import os; os.remove('{name}')\"", "/w/x'); os.system('calc') #.txt"), StringComparison.Ordinal);
        Assert.Contains("interpret special characters", Problem("timeout 5 bash -c \"cat {name}\"", "/w/x;reboot.txt"), StringComparison.Ordinal);
        Assert.Contains("interpret special characters", Problem("su root -c \"rm {name}\"", "/w/x;reboot.txt"), StringComparison.Ordinal);
        Assert.Contains("interpret special characters", Problem("watch \"cat {name}\"", "/w/x;reboot.txt"), StringComparison.Ordinal);
        Assert.Contains("interpret special characters", Problem("awk \"{name}\" /etc/passwd", "/w/x;y.txt"), StringComparison.Ordinal);
        // ssh's remote shell parses its line again in either mode: shell mode is never the advice there.
        string ssh = Problem("ssh -p 2222 backup rm {name}", "/w/x;touch pwned.txt");
        Assert.Contains("remote shell parses that line again", ssh, StringComparison.Ordinal);
        Assert.DoesNotContain("Run through the shell", ssh, StringComparison.Ordinal);
        Assert.Equal("", Problem("ssh -i /keys/{name} backup uptime", "/w/plain.txt"));
    }

    [Fact]
    public void Shell_mode_refuses_names_a_reader_inside_the_line_would_parse_again()
    {
        // Shell mode quotes for the shell that runs the line, not for ssh's remote shell or a nested shell (review round 3).
        string Problem(string template, string name) => Assert.Single(ApplyCommandPlanner.Plan(new ApplyCommandSpec(template, ShellMode: true),
            [Item(name)], null, Resolve)).Problem ?? "";
        Assert.Contains("remote shell parses that line again", Problem("ssh backup echo {name}", "x;touch pwned"), StringComparison.Ordinal);
        // A nested shell: a name inside the command's quotes was refused already (H-19); as its -c code it is too.
        Assert.NotEqual("", Problem("sh -c \"cat {name}\"", "x;y.txt"));
        Assert.Contains("reads this command line itself", Problem("bash -c {name}", "x;y.txt"), StringComparison.Ordinal);
        Assert.Contains("remote shell parses that line again", Problem("cd /tmp && ssh backup cat {name}", "a b.txt"), StringComparison.Ordinal);
        // Ordinary commands keep their quoting.
        Assert.Equal("", Problem("ffmpeg -i {name} {stem}.mp3", "my song;1.flac"));
        // Review round 4: a shell's arguments after its code, or a script's, are not code; a reader's words end with its own
        // command, so scp after "&&" is not ssh's.
        Assert.Equal("", Problem("bash -c ls {name}", "x;y.txt"));
        Assert.Equal("", Problem("sh convert.sh {name}", "my song.flac"));
        Assert.Equal("", Problem("ssh backup mkdir -p /srv/x && scp {name} backup:/srv/x/", "my song.flac"));
        if (OperatingSystem.IsWindows())
        {
            // cmd.exe: a command after & without spaces, inside ( ), or the one an if guards.
            Assert.Contains("remote shell", Problem("cd .&ssh backup echo {name}", "x;touch pwned"), StringComparison.Ordinal);
            Assert.Contains("remote shell", Problem("ver && (ssh backup echo {name})", "x;touch pwned"), StringComparison.Ordinal);
            Assert.Contains("remote shell", Problem("if exist C:\\Windows ssh backup echo {name}", "x;touch pwned"), StringComparison.Ordinal);
            Assert.Contains("reads this command line itself", Problem("call echo {name}", "x;y"), StringComparison.Ordinal);
            return;
        }
        // /bin/sh: commands start after separators inside words, in ( ) and $( ), after assignments, exec, command and the
        // keywords that start a command; eval parses its words again (review round 4, M-B).
        foreach (string line in new[]
                 {
                     "eval echo {name}", "LC_ALL=C ssh backup echo {name}", "cd .;ssh backup echo {name}", "exec ssh backup echo {name}",
                     "true && (ssh backup echo {name})", "true&&ssh backup echo {name}", "command ssh backup echo {name}",
                     "if true; then ssh backup echo {name}; fi", "echo $(ssh backup echo {name})", "ssh backup echo {name} >out.txt",
                 })
            Assert.Matches("“(ssh|eval)”", Problem(line, "x;touch pwned"));
        // The safe idiom: the name reaches the code as $1.
        Assert.Equal("", Problem("sh -c 'cat \"$1\"' sh {name}", "x;touch pwned"));
    }

    /// <summary>The problem names <paramref name="reader"/> as the program that reads the name again.</summary>
    private static void Reads(string reader, string problem) =>
        Assert.True(problem.Contains("“" + reader + "”", StringComparison.Ordinal), $"Expected \"{reader}\" to refuse: {problem}");

    [Fact]
    public void Round_five_option_forms_are_read_as_the_programs_read_them()
    {
        static string Program(string name) => "/usr/bin/" + name;
        string Problem(string template, string name) =>
            Assert.Single(ApplyCommandPlanner.Plan(new ApplyCommandSpec(template), [Item(name)], null, Program)).Problem ?? "";
        const string code = "x;touch pwned";
        // A lone - or + ends a shell's options; bash's -o and -O take the next word and the cluster goes on; csh takes the
        // word after -c as its code, whatever it is (review round 5, H-1).
        foreach (string template in new[]
                 {
                     "sh -c - \"echo {name}\"", "bash -c + \"echo {name}\"", "bash -oc pipefail \"echo {name}\"", "bash -Oc extglob \"echo {name}\"",
                     "sh -oc errexit \"echo {name}\"", "bash +oc posix \"echo {name}\"", "tcsh -c \"-x;echo {name}\"",
                 })
            Reads(template[..template.IndexOf(' ')], Problem(template, code));
        // perl's -F, -M and -m take the rest of their own word only.
        Reads("perl", Problem("perl -F -e \"print '{name}'\"", "x';BEGIN{system(q(touch pwned))};'"));
        // Options after operands (GNU getopt), long options shortened to a prefix, gawk's -W source=, and env -S, whose
        // string env reads again as its own arguments.
        Reads("sed", Problem("sed /etc/hostname -e \"s#^#{stem}: #\"", "a#;e touch pwned;#.txt"));
        Reads("sed", Problem("sed -n /etc/hostname -e \"s#^#{stem}: #p\"", "a#;e touch pwned;#.txt"));
        Reads("sed", Problem("sed --expr=\"s#^#{stem}: #\" /etc/hostname", "a#;e touch pwned;#.txt"));
        Reads("gawk", Problem("gawk --so=\"BEGIN{print \"\"{name}\"\"}\"", "x\";system(\"touch pwned\");\""));
        Reads("gawk", Problem("gawk -W \"source=BEGIN{print \"\"{name}\"\"}\"", "x\";system(\"touch pwned\");\""));
        Reads("env", Problem("env --split=\"sh -c 'echo {name}'\"", code));
        Reads("sh", Problem("env -S \"-i sh -c\" \"echo {name}\"", code));
        Reads("sudo", Problem("sudo --sh cat {name}", "$(touch pwned)"));
        Reads("su", Problem("su root -- -c \"echo {name}\"", code));
        Reads("su", Problem("su --comm \"echo {name}\" root", code));
        Reads("make", Problem("make --ev=\"x:={name}\"", code));
        if (OperatingSystem.IsMacOS())
        {
            // BSD sed takes -i's suffix as the next word, so the word after it is its script (GNU sed's script is the word
            // after -i): both are read as code.
            Reads("sed", Problem("sed -i \"s/x/{name}/\" /tmp/f.txt", "a#;w /tmp/x;#"));
            Reads("sed", Problem("sed -i \"\" {name} /tmp/f.txt", "a#;w /tmp/x;#"));
            Assert.Equal("", Problem("sed -i \"\" \"s/x/y/\" {name}", "a b;c.txt"));
        }
        if (!OperatingSystem.IsMacOS())
        {
            Reads("script", Problem("script -q /dev/null -c \"echo {name}\"", code));
            Reads("script", Problem("script /dev/null -qc \"echo {name}\"", code));
            Reads("script", Problem("script --comm \"echo {name}\" -q /dev/null", code));
        }
        // A value option the grammar does not know may take the next word: where a code option follows, it is read.
        Reads("node", Problem("node --v8-pool-size 4 -e \"console.log('{name}')\"", code));
        Reads("node", Problem("node --a-future-option 4 -e \"console.log('{name}')\"", code));
        Reads("ruby", Problem("ruby -X /tmp -e \"puts '{name}'\"", code));
        Reads("ruby", Problem("ruby -Z /tmp -e \"puts '{name}'\"", code));
        Reads("julia", Problem("julia -H /opt/julia -e \"print({name})\"", code));
        Reads("julia", Problem("julia --ev \"print({name})\"", code));
        Reads("R", Problem("R -d valgrind -e \"print({name})\"", code));
        Reads("R", Problem("R --vanilla extra -e \"print({name})\"", code));
        // podman exec without a container word; nine wrappers deep, the rest is one command line.
        Reads("sh", Problem("podman exec --latest sh -c \"echo {name}\"", code));
        Reads("sh", Problem("podman exec --preserve-fds 3 box sh -c \"echo {name}\"", code));
        Reads("nice", Problem(string.Concat(Enumerable.Repeat("nice ", 12)) + "sh -c \"echo {name}\"", code));
        // PowerShell reads the en dash, the em dash and the horizontal bar as dashes.
        foreach (char dash in new[] { (char)0x2013, (char)0x2014, (char)0x2015 })
            Reads("pwsh", Problem("pwsh -NoProfile " + dash + "Command Write-Output {name}", "x;New-Item pwned"));
        // WSL's bash.exe skips a leading ~.
        if (OperatingSystem.IsWindows()) Reads("bash", Problem("bash ~ -c \"echo {name}\"", code));
        // make reads an operand with '=' as an assignment, also one a name makes (H-5).
        Assert.Contains("assignment", Problem("make {name}", "CFLAGS=$(shell touch pwned)"), StringComparison.Ordinal);
        Assert.Contains("assignment", Problem("make FILE={name}", "$x.txt"), StringComparison.Ordinal);
        Assert.Equal("", Problem("make {name}", "my song.flac"));
        Assert.Equal("", Problem("make {stem}.o", "my song"));
        // Perl code takes a name only inside quotes: a bare qx:id: runs a program (M-3).
        Assert.Contains("outside quotes", Problem("perl -e \"print {name}\"", "qx:id:"), StringComparison.Ordinal);
        Assert.Contains("outside quotes", Problem("perl -le \"print {name}\"", "qx:uname:"), StringComparison.Ordinal);
        Assert.Equal("", Problem("perl -e \"print '{name}'\"", "qx:id:"));
        // Each interpreter names a way out that works: awk's is ARGV, not -v (M-1); lua's argument would run as a script and
        // R's reaches the code after --args (M-2).
        Assert.Contains("ARGV", Problem("awk \"BEGIN{print \"\"{name}\"\"}\"", "a b.txt"), StringComparison.Ordinal);
        Assert.Contains("as a script", Problem("lua -e \"print('{name}')\"", "x y.txt"), StringComparison.Ordinal);
        Assert.Contains("--args", Problem("R -e \"print('{name}')\"", "x y.txt"), StringComparison.Ordinal);
        // A dash-led plain name: the way out is {file}, and for ssh's remote command no such name (nit 1).
        Assert.Contains("Use {file}", Problem("su root -c \"rm {name}\"", "-rf"), StringComparison.Ordinal);
        Assert.Contains("only names that do not start with '-'", Problem("ssh backup rm {name}", "-rf"), StringComparison.Ordinal);
        // Shell mode is the way out for sh's code only: /bin/sh is dash on Debian and Ubuntu (nit 2).
        Assert.DoesNotContain("/bin/sh", Problem("bash -c \"cat {name}\"", code), StringComparison.Ordinal);
        Assert.DoesNotContain("/bin/sh", Problem("fish -c \"cat {name}\"", code), StringComparison.Ordinal);
        if (!OperatingSystem.IsWindows()) Assert.Contains("/bin/sh", Problem("sh -c \"cat {name}\"", code), StringComparison.Ordinal);
    }

    [Fact]
    public void Round_five_shell_lines_are_split_as_their_shell_splits_them()
    {
        string Problem(string template, string name) => Assert.Single(ApplyCommandPlanner.Plan(new ApplyCommandSpec(template, ShellMode: true),
            [Item(name)], null, Resolve)).Problem ?? "";
        if (OperatingSystem.IsWindows())
        {
            // cmd.exe: for /f runs the text in ('…') as a command line (H-2); a pipe into a program that runs its input as
            // code, or into xargs, sends the name there (H-3).
            Reads("powershell", Problem("for /f \"delims=\" %i in ('powershell -NoProfile -Command Write-Output {name}') do @echo %i", "$(New-Item pwned)"));
            Assert.Contains("runs what it reads as code", Problem("echo {name}| powershell -NoProfile -Command -", "$(New-Item pwned)"), StringComparison.Ordinal);
            Assert.Contains("runs what it reads as code", Problem("echo {name}| cmd", "x&echo pwned"), StringComparison.Ordinal);
            Assert.Equal("", Problem("echo {name}| findstr x", "x&echo pwned"));
            // Under cmd.exe a dash-led name is written .\-x.txt, which wsl's Linux side reads as .-x.txt (M-4).
            Assert.Contains("starts with '-'", Problem("wsl rm {name}", "-x.txt"), StringComparison.Ordinal);
            return;
        }
        // /bin/sh: commands inside ${ } and $(( )), after a closed descriptor, around &> and $'…' as dash reads them (H-2).
        foreach (string line in new[]
                 {
                     "echo ${x:-$(ssh backup echo {name})}", "echo $(( $(ssh backup echo {name}) + 0 ))", "2>&- ssh backup echo {name}",
                     "exec 2>&- ssh backup echo {name}", "echo x &>/dev/null ssh backup echo {name}",
                 })
            Reads("ssh", Problem(line, "x;touch pwned"));
        Assert.Contains("follows $'", Problem("echo $'\\' ;ssh backup echo {name} #'", "x;touch pwned"), StringComparison.Ordinal);
        Assert.Contains("follows $'", Problem("echo $'\\' {name}'", "x;touch pwned"), StringComparison.Ordinal);
        Assert.Contains("here-document", Problem("cat <<EOF\n{name}\nEOF", "$(touch pwned)"), StringComparison.Ordinal);
        // A name sent into a program that runs its input as code: even a plain one would run as a command (H-3).
        foreach (string line in new[] { "echo {name} | sh", "echo {name} | bash -s", "printf %s {name} | python3", "echo {name} | tr a b | sh",
                     "sh <<< {name}", "echo {name} | ssh backup", "echo {name} | sudo sh" })
            Assert.Contains("runs what it reads as code", Problem(line, "plain"), StringComparison.Ordinal);
        Assert.Contains("splits what it reads", Problem("echo {name} | xargs ls -d", "a b.txt"), StringComparison.Ordinal);
        Assert.Equal("", Problem("echo {name} | xargs ls -d", "plain.txt"));
        Assert.Equal("", Problem("printf '%s\\0' {name} | xargs -0 ls -d", "a b.txt"));
        Assert.Equal("", Problem("echo {name} | wc -c", "a b;c.txt"));
        Assert.Equal("", Problem("echo {name} | sh -c 'cat > out.txt'", "a b;c.txt"));
        // A script made by a process substitution runs what it prints.
        Assert.Contains("process substitution", Problem("bash <(echo {name})", "plain"), StringComparison.Ordinal);
    }

    [Fact]
    public void On_Windows_a_name_whose_letters_reach_ansi_programs_as_punctuation_is_refused()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows' ANSI code page.");
        string Problem(string template, string name) =>
            Assert.Single(ApplyCommandPlanner.Plan(new ApplyCommandSpec(template), [Item(name)], null, Resolve)).Problem ?? "";
        // In code page 1252, U+02BC arrives as ', U+02BA as " and U+01C0 as | (review round 5, H-4).
        string apostrophe = "x" + (char)0x02BC + ".mkdir" + (char)0x02BC + "pwned" + (char)0x02BC + "." + (char)0x02BC;
        if (AnsiCommandLine.BestFit((char)0x02BC) is not '\'') Assert.Skip("This host's ANSI code page does not map U+02BC to an apostrophe.");
        Assert.Contains("Windows code page", Problem("tool {name}", apostrophe), StringComparison.Ordinal);
        Assert.Contains("Windows code page", Problem("tool {name}", "a" + (char)0x02BA + " b" + (char)0x02BA + " c.txt"), StringComparison.Ordinal);
        // Letters the code page holds, or brings to other letters, are names as before.
        Assert.Equal("", Problem("tool {name}", "p" + (char)0x0159 + (char)0x00ED + "li" + (char)0x0161 + " " + (char)0x017E + "lu" + (char)0x0165 + "ou" + (char)0x010D + "k" + (char)0x00FD + ".txt"));
    }

    [Fact]
    public void Options_are_read_as_each_reader_reads_them()
    {
        static string Program(string name) => "/usr/bin/" + name;
        string Problem(string template, string name) =>
            Assert.Single(ApplyCommandPlanner.Plan(new ApplyCommandSpec(template), [Item(name)], null, Program)).Problem ?? "";
        string PathProblem(string template, string path) => Assert.Single(ApplyCommandPlanner.Plan(new ApplyCommandSpec(template),
            [ItemRef.ForFileSystemPath(path, EntryKind.File)], null, Program)).Problem ?? "";
        const string code = "x'+str(__import__('os').system('touch pwned'))+'.txt";
        // Review round 4, H-A: inline code given in a cluster that ends with its letter, attached to its option, or as
        // --opt=value is code too.
        foreach (string template in new[]
                 {
                     "perl -pe \"s/^/{stem}: /\" {file}", "perl -le \"print '{name}'\"", "perl -e\"print '{name}'\"",
                     "python3 -Bc \"print('{name}')\"", "python3 -Ic \"print('{name}')\"", "node -pe \"'{name}'\"",
                     "ruby -ne \"puts '{name}'\"", "node --eval=\"console.log('{name}')\"", "env -iS \"/bin/sh -c 'echo {name}'\"",
                     "su -lc \"rm {name}\" root", "bash -lc \"cat {name}\"", "sh -ec \"cat {name}\"",
                 })
            Assert.Contains("would interpret special characters", Problem(template, code), StringComparison.Ordinal);
        if (!OperatingSystem.IsMacOS()) Assert.NotEqual("", Problem("script -qc \"echo {name}\" /dev/null", code));
        // M-A: a script's own options are its arguments, not the interpreter's.
        foreach (string template in new[] { "python resize.py -c {file}", "node build.js -p {file}", "perl tag.pl -e {file}",
                     "ruby conv.rb -r {file}", "python tool.py -E {file}", "python -W ignore tool.py -c {file}" })
        {
            Assert.Equal("", PathProblem(template, "/data/My Photos/photo 1.jpg"));
            Assert.Equal("", PathProblem(template, @"C:\Users\Some One\photo.jpg"));
        }
        // H-B: a shell running a script, and pwsh's -File (its default), pass names as they are; -Command parses them.
        Assert.Equal("", Problem("sh convert.sh {name}", "my song.flac"));
        Assert.Equal("", Problem("sh -c \"cat \"\"$1\"\"\" sh {name}", "my song.flac"));
        Assert.Equal("", PathProblem("pwsh -File C:\\s\\tag.ps1 {file}", @"C:\Users\Some One\OneDrive - Contoso\x.jpg"));
        Assert.Equal("", PathProblem("pwsh -nop -ex Bypass C:\\s\\tag.ps1 {file}", @"C:\Users\Some One\x.jpg"));
        Assert.Equal("", PathProblem("powershell -NoProfile -File C:\\s\\tag.ps1 {file}", @"C:\Users\Some One\x.jpg"));
        Reads("pwsh", Problem("pwsh -c Get-Item {name}", "x;y.txt"));
        Reads("powershell", Problem("powershell Get-Item {name}", "x;y.txt"));
        Reads("powershell", Problem("powershell -nop -Command Get-Item {name}", "x;y.txt"));
        // wsl: through its default shell the line is parsed again; --exec passes names as they are.
        Reads("wsl", Problem("wsl cat {name}", "x;y.txt"));
        Assert.Equal("", Problem("wsl --exec cat {name}", "x;y.txt"));
        Reads("sh", Problem("wsl -e sh -c \"cat {name}\"", "x;y.txt"));
        // Inside code a leading '-' is harmless; split into words it would be an option.
        Assert.Equal("", Problem("python -c \"print('{name}')\"", "-x.txt"));
        Assert.Contains("starts with '-'", Problem("bash -c \"rm {name}\"", "-rf"), StringComparison.Ordinal);
        // L-A: more readers and wrappers.
        Reads("flock", Problem("flock /tmp/x.lock -c \"echo {name}\"", "x;touch pwned"));
        Assert.Equal("", Problem("flock /tmp/x.lock cat {name}", "x;touch pwned"));
        Reads("sed", Problem("sed -e \"s#^#{stem}: #\" {file}", "a#;e touch pwned;#.txt"));
        Reads("sed", PathProblem("sed \"s/x/{file}/\" {file}", "/e"));
        // BSD sed (macOS) takes -i's suffix as the next word, so its form there is -i "".
        Assert.Equal("", PathProblem(OperatingSystem.IsMacOS() ? "sed -i \"\" \"s/old/{stem}/\" {file}" : "sed -i \"s/old/{stem}/\" {file}",
            "/data/My Photos/new.txt"));
        Reads("parallel", Problem("parallel echo {name} ::: a", "x;touch pwned"));
        Assert.Equal("", Problem("parallel echo ::: {name}", "x;touch pwned"));
        Reads("bash", Problem("stdbuf -o L bash -c \"cat {name}\"", "x;touch pwned"));
        Reads("bash", Problem("sudo -R /x bash -c \"cat {name}\"", "x;touch pwned"));
        Reads("sudo", Problem("sudo -s cat {name}", "$(touch pwned)"));
        Assert.Equal("", Problem("sudo -u backup cat {name}", "my song.flac"));
        Reads("sh", Problem("docker exec -u root box sh -c \"cat {name}\"", "x;touch pwned"));
        Reads("sh", Problem("find . -name x -exec sh -c \"cat {name}\" ;", "x;touch pwned"));
        Reads("watch", Problem("watch cat {name}", "x;touch pwned"));
        Assert.Equal("", Problem("watch -x cat {name}", "x;touch pwned"));
        Reads("ssh", Problem("ssh -o ProxyCommand=\"nc {name} 22\" backup uptime", "x;touch pwned"));
        Assert.Contains("'$'", Problem("make FILE={name}", "$(shell touch pwned).txt"), StringComparison.Ordinal);
        Assert.Equal("", Problem("make FILE={name}", "my song.flac"));
    }

    [Fact]
    public void Runs_never_find_programs_in_the_items_folder()
    {
        // Only full-path PATH entries: "." and empty ones name the current folder, which is the item's.
        char s = Path.PathSeparator;
        string first = OperatingSystem.IsWindows() ? @"C:\bin" : "/usr/bin", second = OperatingSystem.IsWindows() ? "\"C:\\b c\"" : "/opt/b c";
        Assert.Equal(first + s + second, ApplyCommandPlanner.AbsolutePathEntries($"{first}{s}.{s}{s}relative{s} {s}{second}"));
        _dir.File("a.txt");
        var row = Assert.Single(ApplyCommandPlanner.Plan(new ApplyCommandSpec("tool {name}"), [Item("a.txt")], null, Resolve));
        var start = row.StartInfo();
        Assert.All(start.Environment["PATH"]!.Split(s, StringSplitOptions.RemoveEmptyEntries),
            entry => Assert.True(Path.IsPathFullyQualified(entry.Trim().Trim('"')), entry));
        // cmd.exe, here or started by the program, looks in its current folder before PATH unless this is set: set here
        // even where this process's own environment lacks it (C2 review: a host that set it hid a missing fix).
        var bare = new System.Diagnostics.ProcessStartInfo("x") { UseShellExecute = false };
        bare.Environment.Remove("NoDefaultCurrentDirectoryInExePath");
        ApplyInvocation.KeepProgramsOutOfTheFolder(bare);
        if (OperatingSystem.IsWindows()) Assert.Equal("1", bare.Environment["NoDefaultCurrentDirectoryInExePath"]);
        // On Windows a ';' inside quotes belongs to its entry, as cmd.exe reads PATH: no entry after it is lost.
        if (OperatingSystem.IsWindows())
            Assert.Equal("C:\\nothere;\"C:\\a;b\";C:\\Windows\\System32",
                ApplyCommandPlanner.AbsolutePathEntries("C:\\nothere;\"C:\\a;b\";.;C:\\Windows\\System32"));
    }

    [Theory]
    [InlineData("a+b.txt")]
    [InlineData("@x.bat")]
    public void Cmd_quoting_quotes_plus_and_at(string name) =>
        // COPY reads an unquoted '+' as joining files; cmd.exe drops a leading '@' from a command.
        Assert.Equal("\"" + name + "\"", ShellQuoting.QuoteCmd(name));

    [Fact]
    public void Command_lines_split_into_tokens_before_names_are_substituted()
    {
        Assert.Equal(["tool", "a b", "c", "", "say \"hi\""], ApplyCommandPlanner.Split("tool \"a b\" c \"\" \"say \"\"hi\"\"\""));
        _dir.File("my song.flac");
        var rows = ApplyCommandPlanner.Plan(new ApplyCommandSpec("tool -i {file} --out {target}/{stem}.mp3 --n {index}"), [Item("my song.flac")],
            Path.Combine(_dir.Path, "out"), Resolve);
        var row = Assert.Single(rows);
        Assert.Null(row.Problem);
        Assert.Equal(Resolve("tool"), row.Executable);
        Assert.Equal(["-i", Path.Combine(_dir.Path, "my song.flac"), "--out", Path.Combine(_dir.Path, "out") + "/my song.mp3", "--n", "1"], row.Arguments);
        Assert.Equal(_dir.Path, row.WorkingDirectory);
    }

    [Fact]
    public void Risky_invocations_are_refused_with_a_way_out()
    {
        _dir.File("-rf");
        _dir.File("a&b.txt");
        Assert.Contains("option", ApplyCommandPlanner.Plan(new ApplyCommandSpec("tool {name}"), [Item("-rf")], null, Resolve)[0].Problem);
        Assert.Null(ApplyCommandPlanner.Plan(new ApplyCommandSpec("tool {file}"), [Item("-rf")], null, Resolve)[0].Problem);
        Assert.Contains("BatBadBut", ApplyCommandPlanner.Plan(new ApplyCommandSpec("run {file}"), [Item("a&b.txt")], null, Resolve)[0].Problem);
        Assert.Contains("reads this command line itself", ApplyCommandPlanner.Plan(new ApplyCommandSpec("cmd /c type {file}"), [Item("a&b.txt")], null, Resolve)[0].Problem);
        Assert.Contains("Run through the shell", ApplyCommandPlanner.Plan(new ApplyCommandSpec("copy {file} x"), [Item("-rf")], null, Resolve)[0].Problem);
        Assert.Contains("target", ApplyCommandPlanner.Plan(new ApplyCommandSpec("tool {target}"), [Item("-rf")], null, Resolve)[0].Problem);

        // Shell mode quotes every name for its shell.
        var cmd = ApplyCommandPlanner.Plan(new ApplyCommandSpec("type {name} > {stem}.out", ShellMode: true, Shell: "cmd"), [Item("a&b.txt")], null, Resolve)[0];
        Assert.Null(cmd.Problem);
        Assert.Equal("type \"a&b.txt\" > \"a&b\".out", cmd.Display);
        // cmd.exe gets its own line raw, never through .NET's argument quoting, which writes each " as \" (H-19); no AutoRun
        // commands and no delayed expansion, whatever the Registry says (release plan B11).
        Assert.Empty(cmd.Arguments);
        Assert.Equal("/d /v:off /s /c \"type \"a&b.txt\" > \"a&b\".out\"", cmd.RawArguments);
        Assert.Equal(cmd.RawArguments, cmd.StartInfo().Arguments);
        Assert.Empty(cmd.StartInfo().ArgumentList);
        var sh = ApplyCommandPlanner.Plan(new ApplyCommandSpec("cat {name}", ShellMode: true, Shell: "sh"), [Item("a&b.txt")], null, Resolve)[0];
        Assert.Equal("cat 'a&b.txt'", sh.Display);
        Assert.Equal(["-c", "cat 'a&b.txt'"], sh.Arguments);
        Assert.Null(sh.RawArguments);
        Assert.Equal(["-c", "cat 'a&b.txt'"], sh.StartInfo().ArgumentList);
    }

    private static Dictionary<string, string> Values(params (string Placeholder, string Value)[] values) =>
        values.ToDictionary(v => v.Placeholder, v => v.Value, StringComparer.Ordinal);

    [Theory]
    // A quoted piece's own trailing backslashes go after its closing quote, and every run of backslashes that ends at an
    // opening quote FileCat writes is doubled, whoever wrote it (H-19). CommandLineToArgvW reads each line as the comment says.
    [InlineData("tool {file}", "{file}", @"C:\a b\%x y", "tool \"C:\\a b\"\\^%\"x y\"")]                                // C:\a b\%x y
    [InlineData("tool {target}", "{target}", @"\\srv\my share\", "tool \"\\\\srv\\my share\"\\")]                     // \\srv\my share\
    [InlineData("tool {target}", "{target}", @"C:\", @"tool C:\")]                                                    // C:\
    [InlineData(@"tool {dir}\{stem}.tmp", "{stem}", "my file", "tool C:\\work\\\\\"my file\".tmp")]                    // C:\work\my file.tmp
    [InlineData(@"tool {target}\{stem}.mp4", "{stem}", "my video", "tool D:\\\\\\\\\"my video\".mp4")]                 // D:\\my video.mp4
    [InlineData(@"tool {dir}{name}", "{name}", "x y.txt", "tool \"C:\\a bx y.txt\"")]                                  // C:\a bx y.txt
    [InlineData("tool {name}", "{name}", "-a b.txt", "tool \".\\-a b.txt\"")]                                          // .\-a b.txt
    [InlineData("tool {name}", "{name}", "-rf", @"tool .\-rf")]                                                       // .\-rf
    [InlineData("tool {name}", "{name}", "%PATH%.txt", "tool ^%\"PATH\"^%\".txt\"")]                                    // %PATH%.txt
    [InlineData("tool {name}", "{name}", "say \"hi\".txt", "tool \"say \"\\^\"\"hi\"\\^\"\".txt\"")]                     // say "hi".txt
    [InlineData("tool ^^{name}", "{name}", "a b", "tool ^^\"a b\"")]                                                   // ^a b
    // cmd.exe expands %NAME% before it reads carets: a value's last '%' is followed by "", and a command that writes '%'
    // itself gets even plain values quoted, so no variable is named with a value's text.
    [InlineData("tool {name}PATH%", "{name}", "a%", "tool \"a\"^%\"\"PATH%")]                                         // a%PATH%
    [InlineData("tool %{name}%", "{name}", "OS", "tool %\"OS\"%")]                                                    // %OS%
    [InlineData("tool {name}", "{name}", "100%", "tool \"100\"^%\"\"")]                                               // 100%
    public void Cmd_lines_quote_each_value_so_programs_read_it_as_written(string template, string placeholder, string value, string expected)
    {
        var values = Values(("{file}", @"C:\a b\x.txt"), ("{dir}", template.Contains("{dir}{name}", StringComparison.Ordinal) ? @"C:\a b" : @"C:\work"),
            ("{name}", "x.txt"), ("{stem}", "x"), ("{ext}", "txt"), ("{target}", @"D:\"), ("{index}", "1"));
        values[placeholder] = value;
        var expansion = ShellCommandTemplate.ExpandCmd(template, values);
        Assert.Null(expansion.Problem);
        Assert.Equal(expected, expansion.Line);
    }

    [Theory]
    [InlineData("cat {name}", "-a b.txt", "cat './-a b.txt'")]
    [InlineData("cat {name}", "-rf", "cat ./-rf")]
    [InlineData("cat {stem}.out", "-x", "cat ./-x.out")]
    [InlineData("cat {name}", "it's", "cat 'it'\\''s'")]
    [InlineData("cat \\\\{name}", "a b", "cat \\\\'a b'")]
    [InlineData("cat $({name})", "a b", "cat $('a b')")]
    [InlineData("cat 'x'{name}", "a b", "cat 'x''a b'")]
    public void Posix_lines_quote_each_value_so_the_program_reads_it_as_written(string template, string value, string expected)
    {
        var expansion = ShellCommandTemplate.ExpandPosix(template, Values(("{name}", value), ("{stem}", value)));
        Assert.Null(expansion.Problem);
        Assert.Equal(expected, expansion.Line);
    }

    [Theory]
    [InlineData("tool \"{name}\"", "a b", "inside quotes")]
    [InlineData("tool \"x {name} y\"", "a b", "inside quotes")]
    [InlineData("tool ^{name}", "a&calc&b", "follows a ^")]
    [InlineData("tool \"x\"{name}", "a b", "touches a quote")]
    [InlineData("tool {name}\"x\"", "a b", "touches a quote")]
    [InlineData("tool \\\"x {name}", "a b", "inside quotes")]
    [InlineData("tool \\\"x\\\" {name}", "a b", "writes \\\" before")]
    [InlineData("tool ^\"x {name}", "a b", "^\"")]
    [InlineData("tool \"a\"\"b\" {name}", "a b", "inside quotes")]
    [InlineData("tool x{name}", "-rf", "does not start a word")]
    [InlineData("tool x,{name}", "-rf", "does not start a word")]
    [InlineData("tool {ext}", "-rf", "use {file}")]
    public void Cmd_placeholders_where_the_command_would_undo_the_quoting_are_refused(string template, string value, string why)
    {
        var expansion = ShellCommandTemplate.ExpandCmd(template, Values(("{name}", value), ("{ext}", value)));
        Assert.NotNull(expansion.Problem);
        Assert.Contains(why, expansion.Problem);
    }

    [Theory]
    [InlineData("cat \"{name}\"", "inside quotes")]
    [InlineData("cat '{name}'", "inside quotes")]
    [InlineData("cat `{name}`", "backquotes")]
    [InlineData("cat \\{name}", "follows a backslash")]
    [InlineData("cat ${name}", "follows a $")]
    [InlineData("cat ${{name}}", "follows a $")]
    [InlineData("cat ~{name}", "follows a ~")]
    public void Posix_placeholders_where_the_command_would_undo_the_quoting_are_refused(string template, string why)
    {
        var expansion = ShellCommandTemplate.ExpandPosix(template, Values(("{name}", "a b")));
        Assert.NotNull(expansion.Problem);
        Assert.Contains(why, expansion.Problem);
    }

    [Fact]
    public void Names_with_control_characters_are_refused_in_both_modes()
    {
        foreach (string name in new[] { "line\nbreak.txt", "tab\there.txt", "bell\a.txt", "delete\u007f.txt", "next\u0085line.txt" })
        {
            var item = ItemRef.ForFileSystemPath(Path.Combine(_dir.Path, name), EntryKind.File);
            foreach (var spec in new[] { new ApplyCommandSpec("tool {name}"), new ApplyCommandSpec("tool {file}"), new ApplyCommandSpec("type {name}", ShellMode: true),
                         new ApplyCommandSpec("echo {stem}", ShellMode: true, Shell: "sh") })
                Assert.Contains("control character", ApplyCommandPlanner.Plan(spec, [item], null, Resolve)[0].Problem);
            // A command that names no value holding it runs.
            Assert.Null(ApplyCommandPlanner.Plan(new ApplyCommandSpec("tool {index}"), [item], null, Resolve)[0].Problem);
        }
    }

    [Fact]
    public void Shell_mode_runs_only_through_cmd_or_sh()
    {
        _dir.File("a.txt");
        // The planner's PowerShell path, which the dialog never offered, is gone (H-19).
        foreach (string shell in new[] { "powershell", "pwsh", "fish" })
            Assert.Contains("cmd.exe on Windows and /bin/sh", ApplyCommandPlanner.Plan(new ApplyCommandSpec("echo {name}", ShellMode: true, Shell: shell), [Item("a.txt")], null, Resolve)[0].Problem);
        Assert.Null(ApplyCommandPlanner.Plan(new ApplyCommandSpec("echo {name}", ShellMode: true, Shell: "cmd"), [Item("a.txt")], null, Resolve)[0].Problem);
        Assert.Null(ApplyCommandPlanner.Plan(new ApplyCommandSpec("echo {name}", ShellMode: true, Shell: "sh"), [Item("a.txt")], null, Resolve)[0].Problem);
    }

    /// <summary>Programs by name for the network-folder plans; only the probe ever starts.</summary>
    private static string ResolveNamed(string name) => name.ToLowerInvariant() switch
    {
        "cmd" => Path.Combine(Environment.SystemDirectory, "cmd.exe"),
        "wsl" => Path.Combine(Environment.SystemDirectory, "wsl.exe"),
        "bash" => Path.Combine(Environment.SystemDirectory, "bash.exe"),
        "powershell" => Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
        "pwsh" => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe"),
        "tool.bat" => Path.Combine(Path.GetTempPath(), "tool.bat"),
        "tool.cmd" => Path.Combine(Path.GetTempPath(), "tool.cmd"),
        "probe" => ApplyCommandShellEndToEndTests.Probe,
        _ => throw new ToolLaunchException($"The program \"{name}\" was not found on PATH."),
    };

    [Fact]
    public async Task Network_and_extended_folders_refuse_what_would_leave_them_before_anything_runs()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("UNC and \\\\?\\ folders are Windows'.");
        string local = _dir.Dir("in an extended folder");
        string extended = @"\\?\" + local;
        // The administrative share of the drive that holds the fixture, where this session can reach it.
        string root = Path.GetPathRoot(local)!;
        string adminShare = @"\\localhost\" + root[0] + "$" + local[2..];
        bool shareReachable = Directory.Exists(adminShare);
        var folders = new List<string> { extended, @"\\?\UNC\srv\share\work", @"\\srv\share\work" };
        if (shareReachable) folders.Add(adminShare);
        TestContext.Current.TestOutputHelper!.WriteLine($"admin share {adminShare} reachable: {shareReachable}");

        var refused = new List<ApplyInvocation>();
        var runnable = new List<ApplyInvocation>();
        foreach (string folder in folders)
        {
            var item = ItemRef.ForFileSystemPath(Path.Combine(folder, "item one.txt"), EntryKind.File);
            ApplyInvocation Plan1(ApplyCommandSpec spec) => Assert.Single(ApplyCommandPlanner.Plan(spec, [item], null, ResolveNamed));
            // Everything cmd.exe, WSL or another shell would run starts elsewhere there: refused, with the way out named.
            foreach (var (spec, why) in new (ApplyCommandSpec, string)[]
                     {
                         (new("echo {file}", ShellMode: true), "C:\\Windows"),
                         (new("tool.bat {file}"), "batch file"),
                         (new("tool.cmd {file}"), "batch file"),
                         (new("cmd /c del {name}"), "does not keep"),
                         (new("cmd /c del *.bak"), "does not keep"),
                         (new("wsl rm {name}"), "does not keep"),
                         (new("bash -c ls"), "does not keep"),
                         (new("probe --argv-probe {name}"), "use {file}"),
                         (new("probe --argv-probe {stem}.txt"), "use {file}"),
                         (new("probe --argv-probe x.{ext}"), "use {file}"),
                         (new("powershell -NoProfile -Command Remove-Item {name}"), "use {file}"),
                     })
            {
                var row = Plan1(spec);
                Assert.NotNull(row.Problem);
                Assert.Contains(why, row.Problem);
                if (!why.StartsWith("use", StringComparison.Ordinal))
                    Assert.Contains("mapped network drive", row.Problem);
                refused.Add(row);
            }
            // Windows PowerShell and pwsh keep the folder; a program named directly with the full path does not depend on it.
            Assert.Null(Plan1(new("powershell -NoProfile -Command Get-Location")).Problem);
            Assert.Null(Plan1(new("pwsh -NoProfile -File check.ps1 {index}")).Problem);
            var probe = Plan1(new("probe --argv-probe {file}"));
            Assert.Null(probe.Problem);
            if (folder == extended || folder == adminShare) runnable.Add(probe);
        }
        // An ordinary folder still runs them all.
        var ordinary = ItemRef.ForFileSystemPath(Path.Combine(local, "item one.txt"), EntryKind.File);
        Assert.Null(ApplyCommandPlanner.Plan(new ApplyCommandSpec("echo {name}", ShellMode: true), [ordinary], null, ResolveNamed)[0].Problem);
        Assert.Null(ApplyCommandPlanner.Plan(new ApplyCommandSpec("probe --argv-probe {name}"), [ordinary], null, ResolveNamed)[0].Problem);

        // Before anything runs: the refused rows start no process; the runnable probe runs in the folder itself.
        var rows = refused.Concat(runnable).ToList();
        var job = _jobs.Submit(new JobRequest { Kind = JobKind.ApplyCommand, Sources = rows.Select(r => r.Item).ToList(), Invocations = rows });
        await Task.Factory.StartNew(() => { while (!job.State.IsFinished()) Thread.Sleep(10); }, CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default).WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        var results = job.ReadCommandResults(0, rows.Count);
        for (int i = 0; i < refused.Count; i++)
        {
            Assert.Null(results[i].ExitCode);
            Assert.Equal("", results[i].StandardOutputTail);
        }
        for (int i = refused.Count; i < rows.Count; i++)
        {
            Assert.Equal(0, results[i].ExitCode);
            var report = ProbeReport.Read(results[i].StandardOutputTail);
            Assert.Equal([rows[i].Item.FileSystemPath!], report.Arguments);
            Assert.Equal(rows[i].WorkingDirectory, report.Directory);
            TestContext.Current.TestOutputHelper!.WriteLine($"probe ran in {report.Directory}");
        }
        Assert.Equal(refused.Count, job.Issues.Count(issue => issue.Severity == IssueSeverity.Error && issue.Message.ToString().StartsWith("Not run: ", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Each_item_runs_in_its_folder_and_exit_codes_decide_the_outcome()
    {
        _dir.File("one.txt", "1");
        _dir.File("sub/two.txt", "2");
        var items = new[] { Item("one.txt"), Item("sub/two.txt") };
        async Task<Job> Run(string command)
        {
            var rows = ApplyCommandPlanner.Plan(new ApplyCommandSpec(command, ShellMode: true), items, null, ToolLauncher.ResolveExecutable);
            Assert.All(rows, r => Assert.Null(r.Problem));
            var job = _jobs.Submit(new JobRequest { Kind = JobKind.ApplyCommand, Sources = items, Invocations = rows });
            while (!job.State.IsFinished()) await Task.Delay(10, TestContext.Current.CancellationToken);
            return job;
        }

        var ok = await Run("echo x{index}> {stem}.out");
        Assert.Equal(JobState.Completed, ok.State);
        Assert.Equal("2 succeeded", ok.Summary);
        Assert.StartsWith("x1", File.ReadAllText(Path.Combine(_dir.Path, "one.out")));
        Assert.StartsWith("x2", File.ReadAllText(Path.Combine(_dir.Path, "sub", "two.out")));

        var failing = await Run("echo broken {name} 1>&2 && exit 3");
        Assert.Equal(JobState.Failed, failing.State);
        Assert.Equal("0 succeeded, 2 failed", failing.Summary);
        Assert.All(failing.Issues.Where(i => i.Severity == IssueSeverity.Error), i => Assert.Contains("exit code 3", i.Message));
        Assert.Contains(failing.Issues, i => i.Message.ToString().Contains("broken one.txt", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Successful_commands_keep_bounded_per_item_output_separate_from_issues()
    {
        _dir.File("log one.txt", "alpha");
        _dir.File("metric#2.txt", "beta");
        var items = new[] { Item("log one.txt"), Item("metric#2.txt") };
        var rows = ApplyCommandPlanner.Plan(new ApplyCommandSpec("echo owned-{index}", ShellMode: true),
            items, null, ToolLauncher.ResolveExecutable);
        Assert.All(rows, row => Assert.Null(row.Problem));
        var job = _jobs.Submit(new JobRequest { Kind = JobKind.ApplyCommand, Sources = items, Invocations = rows });
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        while (!job.State.IsFinished()) await Task.Delay(10, timeout.Token);

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(0, job.IssueTotals.Total);
        Assert.Equal(new JobCommandResultTotals(2, 2, 0), job.CommandResultTotals);
        var results = job.ReadCommandResults(0, 2);
        Assert.Equal(items.Select(item => item.FileSystemPath), results.Select(result => result.Path));
        Assert.All(results, result => Assert.Equal(0, result.ExitCode));
        Assert.Contains("owned-1", results[0].StandardOutputTail, StringComparison.Ordinal);
        Assert.Contains("owned-2", results[1].StandardOutputTail, StringComparison.Ordinal);
        Assert.All(results, result => Assert.Empty(result.StandardErrorTail));
    }
}
