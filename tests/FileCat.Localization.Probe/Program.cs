using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.State;
using FileCat.Localization.Probe;

// Starts FileCat's texts as an entry point does, and prints one JSON object with what became of the process.
//   [--ui-language <id>] [--kind application|terminal|worker] [--settings <folder> | --freeze]
//   [--elevated]                     what the process takes itself for, whoever runs it
//   [--registry <file>]              the languages of a compiled registry instead of this build's
//   [--system-languages <tag>,<tag>] the system's list instead of the one of this account
//   [--log <file>]                   where the diagnostic lines go once the language is fixed
//   --last-error                     alone: the code of the last system call after each of the process's first texts, set to 4711 before
//   console <language> [detached | <code page>]
//                                    alone: writes one text as an entry point does, and nothing else; on Windows without the console of
//                                    the process, or after it was given this code page
if (args is ["--last-error"])
{
    Marshal.SetLastPInvokeError(4711);
    var first = UnitsMsg.BytesText(1_234_567);
    int afterFirst = Marshal.GetLastPInvokeError();
    Marshal.SetLastPInvokeError(4711);
    string rendered = first.ToString();
    int afterRendering = Marshal.GetLastPInvokeError();
    Marshal.SetLastPInvokeError(4711);
    string english = first.ToEnglish();
    int afterEnglish = Marshal.GetLastPInvokeError();
    Marshal.SetLastPInvokeError(4711);
    string joined = Fmt.LabelValue(first, LocalizedText.Rendered("1")).ToString();
    Console.WriteLine(new JsonObject
    {
        ["afterFirst"] = afterFirst, ["afterRendering"] = afterRendering, ["afterEnglish"] = afterEnglish, ["afterJoiner"] = Marshal.GetLastPInvokeError(),
        ["texts"] = $"{rendered}|{english}|{joined}",
    }.ToJsonString());
    return;
}

if (args is ["console", var printed, .. var how])
{
    if (OperatingSystem.IsWindows() && how is [var of]) WindowsConsoleOfProcess.Set(of);
    Loc.Start(printed, StartKind.Application, CoreCatalog.Table);
    ConsoleText.WriteLine(ConsoleText.Target.Out, UnitsMsg.UnknownSizeText);
    return;
}

var (argument, options, _) = LanguageArguments.Take(args, 0);
var kind = Enum.Parse<StartKind>(ValueOf("--kind") ?? nameof(StartKind.Application), ignoreCase: true);
var languages = ValueOf("--registry") is { } registry ? LanguageRegistry.Parse(File.ReadAllBytes(registry)) : LanguageRegistry.All;
Func<IReadOnlyList<string>> systemLanguages = ValueOf("--system-languages") is { } tags ? () => tags.Split(',') : SystemLanguages.Read;
using var authority = ProcessAuthority.Assume(options.Contains("--elevated"));
var (cultureBefore, uiCultureBefore) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
var text = UnitsMsg.BytesText(1_234_567);

var decision = Loc.Start(argument, kind, languages, systemLanguages, [CoreCatalog.Table]);
var decisionAfterStart = Loc.Decision;
bool isCachedAfterStart = IsCached();
if (ValueOf("--settings") is { } settings) decision = Loc.OpenProfile(settings);
else if (options.Contains("--freeze")) Loc.Freeze();
var pending = Loc.PendingDiagnostics;
if (ValueOf("--log") is { } log) Loc.FlushDiagnostics(line => File.AppendAllText(log, line + "\n"));

Console.WriteLine(new JsonObject
{
    ["language"] = decision.Language.Id,
    ["source"] = decision.Source.ToString(),
    ["previewOffer"] = decision.PreviewOffer?.Id,
    ["matchedSystemTag"] = decision.MatchedSystemTag,
    ["suppressed"] = decision.Suppressed?.Id,
    ["disabledChoice"] = decision.DisabledChoice?.Id,
    ["textLanguage"] = Loc.Language.Id,
    ["currentUICulture"] = CultureInfo.CurrentUICulture.Name,
    ["defaultThreadCurrentUICulture"] = CultureInfo.DefaultThreadCurrentUICulture?.Name,
    ["uiCultureBefore"] = uiCultureBefore.Name,
    ["systemUICulture"] = Loc.SystemUICulture.Name,
    ["cultureBefore"] = cultureBefore.Name,
    ["currentCulture"] = CultureInfo.CurrentCulture.Name,
    ["defaultThreadCurrentCulture"] = CultureInfo.DefaultThreadCurrentCulture?.Name,
    ["numbers"] = Loc.Regional.Numbers.Name,
    ["dates"] = Loc.Regional.Dates.Name,
    ["keyNames"] = KeyNames.DefaultUse.ToString(),
    ["windowsLanguages"] = OperatingSystem.IsWindows() ? ListOf(WindowsLanguages.OfProcess()) : null,
    ["decisionAfterStart"] = MembersOf(decisionAfterStart),
    ["decision"] = MembersOf(Loc.Decision),
    ["pendingDiagnostics"] = ListOf(pending),
    ["cachedAfterStart"] = isCachedAfterStart,
    ["cachedAfterFreeze"] = IsCached(),
    // From here on the language is fixed, or a worker's was from the start.
    ["secondStart"] = Loc.Start("qps-ploc", StartKind.Terminal, languages, systemLanguages, []).Language.Id,
    ["secondOpenProfile"] = ProblemOf(() => Loc.OpenProfile(null)),
    ["secondFreeze"] = ProblemOf(Loc.Freeze),
}.ToJsonString());

string? ValueOf(string option) => Array.IndexOf(options, option) is >= 0 and var at ? options[at + 1] : null;

bool IsCached() => ReferenceEquals(text.ToString(), text.ToString());

static JsonObject MembersOf(LanguageDecision decision) =>
    new() { ["language"] = decision.Language.Id, ["source"] = decision.Source.ToString(), ["storedChoice"] = decision.StoredChoice };

static JsonArray ListOf(IEnumerable<string> texts) => [.. texts.Select(t => JsonValue.Create(t))];

static string? ProblemOf(Action action)
{
    try
    {
        action();
        return null;
    }
    catch (Exception ex)
    {
        return ex.GetType().Name;
    }
}
