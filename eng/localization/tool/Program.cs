using System.Text;
using FileCat.Localization.Tool;

// Findings quote FileCat's texts, which hold characters that a console's code page may lack. A build, a script and a job
// read them through a pipe, which gets UTF-8 on every system; a console keeps its own encoding.
using var output = Redirect(Console.IsOutputRedirected, Console.OpenStandardOutput);
using var error = Redirect(Console.IsErrorRedirected, Console.OpenStandardError);
return ToolMain.Run(args, output ?? Console.Out, error ?? Console.Error);

static StreamWriter? Redirect(bool redirected, Func<Stream> open) =>
    redirected ? new StreamWriter(open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { AutoFlush = true } : null;
