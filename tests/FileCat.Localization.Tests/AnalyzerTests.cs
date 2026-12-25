using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>
/// The rules of <c>CONVERSION_RULES.md</c> §9.2. In the code of a test each line that breaks rules names them at its end; every
/// other line is code that has to stay allowed.
/// </summary>
public sealed class AnalyzerTests(ProductFixture product) : IClassFixture<ProductFixture>
{
    [Fact]
    public void A01_a_text_outside_the_catalogs_is_reported() => product.Check("""
        class Checked
        {
            const string Reason = "The drive is full."; // A-01
            static string Of(TextBlock block, int count)
            {
                block.Text = "Copy"; // A-01
                block.Text = $"Copied {count} files"; // A-01
                block.Text = "Copied " + count + " files"; // A-01
                block.Text = SampleMsg.CopyStarted;
                block.Text = "…";
                return string.Format("{0} of {1}", count, count); // A-01
            }
        }
        """);

    [Fact]
    public void Counts_a_letter_with_a_placeholder() => product.Check("""
        class Checked
        {
            static void Show(TextBlock block, double seconds)
            {
                block.Text = $"{seconds} s"; // A-01
                block.Text = $"{seconds} · ";
            }
        }
        """);

    [Fact]
    public void A02_code_that_reads_a_text_is_reported() => product.Check("""
        class Checked
        {
            [DisplayText] string Title { get; set; } = "";
            object Of(string word, LocalizedText text, bool has)
            {
                has = SampleMsg.CopyStarted == word; // A-02
                has = word != SampleMsg.CopyStarted; // A-02
                has = SampleMsg.CopyStarted.Equals(word); // A-02
                has = SampleMsg.CopyStarted is "yes"; // A-02
                has = Fmt.Number(3) == word; // A-02
                has = Title.Contains(word); // A-02
                has = Title.StartsWith(word); // A-02
                has = Title.EndsWith(word); // A-02
                has = Title.IndexOf(word) > 0; // A-02
                has = Regex.IsMatch(Title, "x+"); // A-02
                word = Title.Replace("a", "b"); // A-02
                word = Title.Split(' ')[0]; // A-02
                word = Title.Substring(1); // A-02
                word = Title[1..]; // A-02
                word = Title.Trim('.'); // A-02
                word = text.ToString().TrimEnd('.'); // A-02
                has = text.ToString() == word; // A-02
                has = Title == null;
                has = word.Contains("x");
                word = Title.Trim();
                return Title switch { "yes" => 1, _ => 2 }; // A-02
            }
        }
        """);

    [Fact]
    public void Equality_of_two_LocalizedText_values_is_allowed() => product.Check("""
        class Checked
        {
            static bool Of(LocalizedText a, LocalizedText b) => a == b || a != b || a.Equals(b) || a == LocalizedText.Empty;
        }
        """);

    [Fact]
    public void A03_changing_the_case_of_a_text_or_padding_it_is_reported() => product.Check("""
        class Checked
        {
            static string Of(string word, LocalizedText text)
            {
                word = SampleMsg.CopyStarted.ToUpperInvariant(); // A-03
                word = text.ToString().ToLower(); // A-03
                word = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(SampleMsg.CopyStarted); // A-03
                word = char.ToUpper(SampleMsg.CopyStarted[0]).ToString(); // A-03
                word = SampleMsg.CopyStarted.PadRight(20); // A-03
                word = SampleMsg.CopyStarted.PadLeft(20); // A-03
                return word.ToUpperInvariant().PadLeft(20);
            }
        }
        """);

    [Fact]
    public void A04_joining_texts_outside_Fmt_is_reported() => product.Check("""
        class Checked
        {
            static string Of(string word, LocalizedText[] texts, StringBuilder lines)
            {
                word = SampleMsg.CopyStarted + " " + SampleMsg.NameWasCopied(word); // A-04
                word = $"{SampleMsg.CopyStarted} {SampleMsg.CopyStopped}"; // A-04
                word = string.Concat(SampleMsg.CopyStarted, SampleMsg.CopyStopped); // A-04
                word = string.Join(" ", texts.Select(t => t.ToString())); // A-04
                word = SampleMsg.CopyStarted + " Then it stopped."; // A-01, A-04
                word = SampleMsg.CopyStarted + (word.Length == 0 ? "" : "\n" + SampleMsg.CopyStopped); // A-04
                string more = word.Length == 0 ? "" : $" · {SampleMsg.CopyStopped}";
                word = SampleMsg.CopyStarted + more; // A-04
                word = SampleMsg.CopyStarted + (word.Length == 0 ? "" : "\n"); // no second text
                lines.Append(SampleMsg.CopyStarted).Append(' ').Append(SampleMsg.CopyStopped); // A-04
                lines.AppendLine(SampleMsg.CopyStarted).AppendLine(SampleMsg.CopyStopped);
                word = " " + SampleMsg.CopyStarted;
                return Fmt.Sentences(texts).ToString();
            }
        }
        """);

    [Fact]
    public void A05_formatting_a_value_for_people_outside_Fmt_is_reported() => product.Check("""
        class Checked
        {
            static string Of(TextBlock block, int count, DateTime time)
            {
                block.Text = count.ToString("N0", CultureInfo.CurrentCulture); // A-05
                block.Text = $"{count:N0}"; // A-05
                block.Text = time.ToString("d"); // A-05
                block.Text = SampleMsg.VersionIs(count.ToString("X2")); // A-05
                block.Text = SampleMsg.NameWasCopied($"{count:000}"); // A-05
                block.Text = Fmt.Number(count);
                block.Text = SampleMsg.VersionIs(time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                return count.ToString("N0", CultureInfo.CurrentCulture);
            }
        }
        """);

    [Fact]
    public void A06_setting_a_culture_or_reading_the_language_is_reported() => product.Check("""
        class Checked
        {
            static object Of(CultureInfo culture)
            {
                CultureInfo.CurrentCulture = culture; // A-06
                CultureInfo.CurrentUICulture = culture; // A-06
                CultureInfo.DefaultThreadCurrentCulture = culture; // A-06
                CultureInfo.DefaultThreadCurrentUICulture = culture; // A-06
                System.Threading.Thread.CurrentThread.CurrentUICulture = culture; // A-06
                return (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture); // A-06
            }
        }
        """);

    [Fact]
    public void Scope_calls_are_allowed_only_in_the_listed_members()
    {
        using var english = product.With("englishScopeSites", "FileCat.App.Checked.Save");
        using var language = product.With("languageScopeSites", "FileCat.App.Checked.Offer");
        product.Check("""
            class Checked
            {
                static void Save() { using (Loc.EnglishScope()) { } }
                static void Offer(UiLanguage language) { using (Loc.LanguageScope(language)) { } }
                static void Other(UiLanguage language, string id)
                {
                    using (Loc.EnglishScope()) { } // A-06
                    using (Loc.LanguageScope(language)) { } // A-06
                    using (Loc.UseForTest(id)) { } // A-06
                }
            }
            """);
    }

    [Fact]
    public void A07_an_exception_that_loses_its_message_is_reported() => product.Check("""
        class Checked
        {
            static Exception Of(string name, LocalizedText text, Exception inner)
            {
                if (name.Length == 1) return new IOException(SampleMsg.CopyStarted); // A-07
                if (name.Length == 2) return new IOException(SampleMsg.NameWasCopied(name), inner); // A-07
                if (name.Length == 3) return new IOException(text.ToString()); // A-07
                if (name.Length == 4) return Fault.New<IOException>(SampleMsg.CopyStoppedText, inner);
                if (name.Length == 5) return Fault.Attach(new IOException(SampleMsg.CopyStoppedText.ToString(), 5), SampleMsg.CopyStoppedText);
                return new ArgumentNullException(nameof(name));
            }
        }
        """);

    [Fact]
    public void Fault_New_for_a_type_without_a_message_constructor_is_reported() => product.Check("""
        sealed class WithoutMessage : Exception;
        sealed class WithoutInner(string message) : Exception(message);
        class Checked
        {
            static Exception Of(int which, LocalizedText text, Exception inner) => which switch
            {
                1 => Fault.New<WithoutMessage>(text), // A-07
                2 => Fault.New<WithoutInner>(text, inner), // A-07
                3 => Fault.New<WithoutInner>(text),
                _ => Fault.New<IOException>(text, inner),
            };
        }
        """);

    [Fact]
    public void A08_a_text_in_a_log_or_a_rendered_notification_is_reported() => product.Check("""
        using FileCat.App.ViewModels;
        using FileCat.Core.Diagnostics;
        class Checked
        {
            static void Of(LocalizedText text, Exception error)
            {
                AppLog.Info(SampleMsg.CopyStarted); // A-08
                AppLog.Info($"copying failed: {error.Message}"); // A-08
                AppLog.Info($"copying failed: {text}"); // A-08
                AppLog.Info("copying failed: " + error); // A-08
                AppLog.Info($"copying failed: {Fault.English(error)}");
                AppLog.Warn("copying failed", error);
                MainViewModel.Notify(SampleMsg.CopyStarted); // A-08
                MainViewModel.Notify(error.Message); // A-08
                MainViewModel.Notify(LocalizedText.Rendered(SampleMsg.CopyStarted)); // A-08
                MainViewModel.Notify(SampleMsg.CopyStoppedText);
            }
        }
        """);

    [Fact]
    public void A09_escaping_a_value_twice_is_reported() => product.Check("""
        using FileCat.App.Services;
        class Checked
        {
            static string Of(string name)
            {
                name = Formatters.SafeName(SampleMsg.CopyStarted); // A-09
                name = SampleMsg.NameWasCopied(Formatters.SafeName(name)); // A-09
                name = SampleMsg.ProgramAnswered(Formatters.SafeName(name)); // A-09
                return SampleMsg.NameWasCopied(name) + Formatters.SafeName(name);
            }
        }
        """);

    [Fact]
    public void A12_an_exception_whose_message_comes_from_elsewhere_is_reported() => product.Check("""
        sealed class Problem(string message) : Exception(message);
        class Checked
        {
            string _reason = "";
            Exception Of(Exception other, string reason, LocalizedText text) => reason.Length switch
            {
                1 => new IOException(other.Message, other), // A-12
                2 => new IOException(reason), // A-12
                3 => new IOException(_reason), // A-12
                4 => new Problem(other.Message), // A-12
                5 => new ArgumentException(null, nameof(reason)),
                6 => new ObjectDisposedException(_reason),
                _ => Fault.New<IOException>(text, other),
            };

            static void Open(Exception system)
            {
                // l10n: technical (the system's own message)
                if (system.HResult > 0) throw new IOException(system.Message);
                if (system.HResult < 0) throw new IOException(system.Message); // A-12
            }
        }
        """);

    [Fact]
    public void A13_a_text_that_is_rendered_before_the_language_is_final_is_reported() => product.Check("""
        class Checked
        {
            static readonly string s_title = SampleMsg.CopyStarted; // A-13
            static readonly string s_number = Fmt.Number(3); // A-13
            static readonly LocalizedText s_text = SampleMsg.CopyStoppedText;
            static readonly Func<string> s_later = () => SampleMsg.CopyStarted;
            static string Title { get; } = SampleMsg.CopyStarted; // A-13
            static string s_other;
            static Checked() { s_other = SampleMsg.CopyStoppedText.ToString(); } // A-13
            readonly string _title = SampleMsg.CopyStarted;
            static string Now => SampleMsg.CopyStarted;

            // LINQ and the collections run a function at once; whoever keeps a function runs it later.
            static readonly LocalizedText[] s_texts = [SampleMsg.CopyStoppedText];
            static readonly string[] s_titles = [.. s_texts.Select(text => text.ToString())]; // A-13
            static readonly string[] s_converted = Array.ConvertAll(s_texts, text => text.ToString()); // A-13
            static readonly Func<string> s_kept = Keep(() => SampleMsg.CopyStarted);
            static Func<string> Keep(Func<string> text) => text;
        }
        """);

    [Fact]
    public void A14_a_string_where_the_terminal_needs_the_text_is_reported()
    {
        using var sinks = product.With("terminalSinks", "FileCat.Terminal.TerminalFrame.Put#text", "FileCat.Terminal.TerminalFrame.Status");
        product.Check("""
            class Checked
            {
                static void Of(TerminalFrame frame, string name, LocalizedText text)
                {
                    frame.Put(0, 0, SessionMsg.TypedWordPlain); // A-14
                    frame.Put(0, 0, text.ToString()); // A-14
                    frame.Status = SessionMsg.TypedWordPlain; // A-14
                    frame.Put(0, 0, SessionMsg.TypedWordPlainText);
                    frame.Put(0, 0, name);
                }
            }
            """, ProductFixture.Terminal);
    }

    [Fact]
    public void A14_the_width_steps_of_a_message_are_texts()
    {
        using var sinks = product.With("terminalSinks", "FileCat.Terminal.Messages.Checked.FitKeys#variants");
        product.Check("""
            static class PagesMsg
            {
                public static IReadOnlyList<LocalizedText> PageKeys => [];
                public static string PageTitle => "";
            }
            class Checked
            {
                static void FitKeys(int width, IReadOnlyList<LocalizedText> variants) { }
                static void FitKeys(int width, params string[] variants) { }
                static void Of()
                {
                    FitKeys(60, PagesMsg.PageKeys);
                    FitKeys(60, PagesMsg.PageTitle); // A-14
                }
            }
            """, ProductFixture.Terminal, "FileCat.Terminal.Messages");
    }

    [Fact]
    public void A15_using_the_messages_of_another_component_is_reported() => product.Check("""
        class Checked
        {
            static object Of() => FileCat.App.Messages.SampleMsg.CopyStarted;
            static object Other() => FileCat.Core.Messages.ListsMsg.CountMore(3); // A-15
            static object Table() => FileCat.Core.Messages.CoreCatalog.Table; // A-15
        }
        static class ProcessCatalogs
        {
            static object Table() => FileCat.Core.Messages.CoreCatalog.Table;
        }
        """);

    [Fact]
    public void A16_an_English_document_that_takes_a_shown_text_is_reported()
    {
        using var documents = product.With("englishDocuments", "FileCat.App.Checked.Report");
        product.Check("""
            class Checked
            {
                [DisplayText] static string Title => SampleMsg.CopyStarted;
                static string Report(
                    [DisplayText] string title, // A-16
                    string name)
                {
                    return title + Title; // A-04, A-16
                }
                static string Other([DisplayText] string title) => title;
            }
            """);
    }

    [Fact]
    public void A17_a_key_chord_in_a_text_is_reported() => product.Check("""
        using FileCat.Core.Commands;
        class Checked
        {
            static string Of(KeyChord key, KeyChord? maybe, KeyChord[] keys, string text)
            {
                text = $"{key}"; // A-17
                text = "" + key; // A-17
                text = string.Join(", ", keys); // A-17
                text = key.ToString(); // A-17
                text = maybe.ToString(); // A-17
                text = maybe?.ToString() ?? text; // A-17
                return KeyNames.Display(key) + key.ToInvariantString();
            }
        }
        """);

    [Fact]
    public void A18_a_text_that_goes_to_the_console_past_ConsoleText_is_reported()
    {
        using var workers = product.With("workerMembers", "FileCat.App.Checked.RunWorker");
        product.Check("""
            class Checked
            {
                static void Refuse(LocalizedText refusal, string word, TextWriter writer)
                {
                    Console.WriteLine(SampleMsg.CopyStarted); // A-18
                    Console.Write(refusal); // A-18
                    Console.Error.WriteLine(refusal.ToString()); // A-18
                    Console.Out.Write(Fmt.Number(3)); // A-18
                    string line = refusal;
                    Console.Error.WriteLine(line); // A-18
                    ConsoleText.WriteLine(ConsoleText.Target.Error, refusal);
                    Console.WriteLine(word);
                    writer.WriteLine(refusal);
                }
                static void RunWorker(LocalizedText refusal) => Console.Error.WriteLine(refusal.ToEnglish());
            }
            """);
    }

    [Fact]
    public void A18_a_text_that_goes_to_the_clipboard_past_TextClipboard_is_reported() => product.Check("""
        class Checked
        {
            static async Task Copy(Avalonia.Input.Platform.IClipboard clipboard, string path)
            {
                await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, SampleMsg.CopyStarted); // A-18
                await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, path); // A-18
                await FileCat.App.Services.TextClipboard.SetTextAsync(clipboard, SampleMsg.CopyStarted);
                await FileCat.App.Services.TextClipboard.SetExactAsync(clipboard, path);
            }
        }
        """);

    [Theory]
    [InlineData("A-02", """
        var text = SampleMsg.CopyStarted;
        bool has = (word.Length > 3 ? text : "") == word; // A-02
        """)]
    [InlineData("A-05", """
        string number = word.Length.ToString("N0");
        block.Text = number; // A-05
        """)]
    [InlineData("A-07", """
        string message = word.Length switch { 1 => SampleMsg.CopyStarted, _ => word };
        throw new IOException(message); // A-07
        """)]
    [InlineData("A-08", """
        string line = SampleMsg.CopyStarted;
        FileCat.Core.Diagnostics.AppLog.Info(line); // A-08
        """)]
    [InlineData("A-09", """
        string name = FileCat.App.Services.Formatters.SafeName(word);
        block.Text = SampleMsg.NameWasCopied(name); // A-09
        """)]
    public void Value_is_followed_through_locals(string rule, string statements)
    {
        Assert.Contains($"// {rule}", statements, StringComparison.Ordinal);
        product.Check($$"""
            class Checked
            {
                static void Of(TextBlock block, string word)
                {
            {{statements}}
                }
            }
            """);
    }

    [Fact]
    public void Value_is_followed_through_locals_to_a_terminal_sink()
    {
        using var sinks = product.With("terminalSinks", "FileCat.Terminal.TerminalFrame.Put#text");
        product.Check("""
            class Checked
            {
                static void Of(TerminalFrame frame, string? name)
                {
                    string text = name ?? SessionMsg.TypedWordPlain;
                    frame.Put(0, 0, text); // A-14
                }
            }
            """, ProductFixture.Terminal);
    }

    [Fact]
    public void Value_is_followed_to_the_name_that_a_test_gives_it() => product.Check("""
        class Checked
        {
            [DisplayText] static string? Title() => null;
            static bool Of(string word)
            {
                if (Title() is not { } title) return false;
                return title == word; // A-02
            }
            static bool Behind(string word)
            {
                return Title() is { } title
                    && title == word; // A-02
            }
        }
        """);

    [Fact]
    public void Mark_on_a_list_says_it_of_each_of_its_texts() => product.Check("""
        class Checked
        {
            [DisplayText] string[] Notes => [];
            [DisplayText] List<string> Rows { get; } = [];
            string[] Files => [];
            bool Of(string word, int index)
            {
                bool has = Files[index] == word;
                has = Notes[index] == word; // A-02
                return Rows[0] == word; // A-02
            }
        }
        """);

    [Fact]
    public void Value_is_not_followed_into_a_field_or_another_method() => product.Check("""
        class Checked
        {
            string _title = "";
            string Unmarked() => SampleMsg.CopyStarted;
            [DisplayText] string Marked() => SampleMsg.CopyStarted;
            bool Of(string word)
            {
                _title = SampleMsg.CopyStarted;
                bool has = _title == word || Unmarked() == word;
                return Marked() == word; // A-02
            }
        }
        """);

    [Fact]
    public void Rules_about_formatting_do_not_apply_in_the_formatting_engine() => product.Check("""
        class Checked
        {
            static string Of(string word)
            {
                CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
                if (SampleMsg.CopyStarted == word) return SampleMsg.CopyStarted.PadLeft(3);
                return SampleMsg.CopyStarted + SampleMsg.CopyStopped + "a letter"; // A-01
            }
        }
        """, inNamespace: "FileCat.Core.Localization");

    [Fact]
    public void P01_an_attribute_argument_is_technical() => product.Check("""
        class Checked
        {
            [Obsolete("Call the other member.")] public static string Old => "Call the other member."; // A-01
        }
        """);

    [Fact]
    public void P02_a_log_message_is_technical() => product.Check("""
        using FileCat.Core.Diagnostics;
        sealed class Events : System.Diagnostics.Tracing.EventSource
        {
            [System.Diagnostics.Tracing.Event(1)] public void Started(string what) => WriteEvent(1, what);
        }
        class Checked
        {
            static void Of(int count, Events events)
            {
                AppLog.Info("the cache is empty");
                AppLog.Info($"read {count} rows " + (count > 1 ? "in one step" : "at once"));
                System.Diagnostics.Debug.WriteLine("the cache is empty");
                events.Started("the cache is empty");
                Console.Error.WriteLine("The cache is empty."); // A-01
            }
        }
        """);

    [Fact]
    public void P02_a_workers_console_output_is_technical()
    {
        const string code = """
            class Checked
            {
                static void Serve()
                {
                    Console.Error.WriteLine("the request is too long");
                    Console.Out.WriteLine("ready now");
                    Console.WriteLine("ready now");
                }
                static void Show() => Console.WriteLine("Ready now."); // A-01
            }
            """;
        using (product.With("workerMembers", "FileCat.App.Checked.Serve")) product.Check(code);
        using (product.With("workerFiles", "src/FileCat.App/Checked.cs")) product.Check(code.Replace(" // A-01", "", StringComparison.Ordinal));
    }

    [Fact]
    public void P03_a_parameters_name_is_technical() => product.Check("""
        class Checked
        {
            static void Of(object value, int count)
            {
                ArgumentNullException.ThrowIfNull(value, "the value");
                ObjectDisposedException.ThrowIf(count < 0, typeof(Checked));
                if (count == 1) throw new ArgumentOutOfRangeException("count");
                if (count == 2) throw new ObjectDisposedException("the session");
                if (count == 3) throw new ArgumentException("The count is wrong.", "count"); // A-01
                throw new ArgumentException(nameof(value));
            }
        }
        """);

    [Fact]
    public void P04_what_a_value_is_compared_with_is_technical() => product.Check("""
        class Checked
        {
            static object Of(string word, Dictionary<string, int> known)
            {
                if (word == "open file" || word.StartsWith("open") || word is "close" or "quit" || "open file".Equals(word)) return 1;
                if (known.ContainsKey("open file") || known["open file"] > 0) return 2;
                switch (word) { case "save as": return 3; }
                known = new() { ["save as"] = 1 };
                return word switch { "print now" => "Printing now", _ => 5 }; // A-01
            }
        }
        """);

    [Fact]
    public void P05_a_format_is_technical() => product.Check("""
        class Checked
        {
            static object Of(DateTime time, string word, int count) => count switch
            {
                1 => time.ToString("dddd d MMMM"),
                2 => DateTime.ParseExact(word, "dd MMM yyyy", CultureInfo.InvariantCulture),
                3 => count.ToString("0 items"),
                4 => string.Format("{0}: {1}", count, word),
                _ => string.Format("{0} files", count), // A-01
            };
        }
        """);

    [Fact]
    public void P06_a_path_and_a_command_line_are_technical() => product.Check("""
        class Checked
        {
            static string Open(string path, string title) => path + title;
            static object Of(string folder)
            {
                folder = Path.Combine(folder, "Program Files", "FileCat data");
                folder = Environment.GetEnvironmentVariable("ProgramFiles(x86)") ?? folder;
                var start = new System.Diagnostics.ProcessStartInfo("tool name");
                start.ArgumentList.Add("--no options");
                var names = new System.Collections.ObjectModel.Collection<string>();
                names.Add("No options"); // A-01
                if (File.Exists("read me.txt")) return new Uri("https://www.filecat.eu/help");
                return Open("/etc/fstab", "Drive table"); // A-01
            }
        }
        """);

    [Fact]
    public void P07_a_JSON_or_XML_name_is_technical() => product.Check("""
        class Checked
        {
            static object Of(System.Text.Json.Utf8JsonWriter writer)
            {
                writer.WriteString("lastFolder", "C:/Users/Public");
                writer.WritePropertyName("lastFolder");
                return new System.Xml.Linq.XElement("item", new System.Xml.Linq.XAttribute("name", "first"));
            }
        }
        """);

    [Fact]
    public void P08_a_controls_name_or_a_binding_is_technical() => product.Check("""
        class Checked
        {
            static object Of(TextBlock block)
            {
                block.Name = "Title";
                block.Tag = "first row";
                Avalonia.Automation.AutomationProperties.SetAutomationId(block, "Panel.Title");
                Avalonia.Automation.AutomationProperties.SetName(block, "Panel title"); // A-01
                block.FindResource("AccentBrush");
                Avalonia.Thickness.Parse("four");
                Avalonia.AvaloniaProperty.Register("IsBusy");
                return new Avalonia.Data.Binding("Item.Name");
            }
        }
        """);

    [Fact]
    public void P09_a_regular_expression_is_technical() => product.Check("""
        partial class Checked
        {
            static bool Of(string word) => Regex.IsMatch(word, "^open (file|folder)") || new Regex("open file").IsMatch(word);
            [GeneratedRegex("^open (file|folder)")] private static partial Regex Command();
        }
        """);

    [Fact]
    public void P10_a_text_without_a_word_is_technical() => product.Check("""
        class Checked
        {
            static void Of(TextBlock block, int count)
            {
                block.Text = " · ";
                block.Text = "⟳";
                block.Text = "100 %";
                block.Text = $"{count}/{count}";
                block.Text = "x";
                block.Text = "ok"; // A-01
            }
        }
        """);

    [Fact]
    public void P11_a_token_is_technical() => product.Check("""
        [Tokens]
        static class Checked
        {
            const string FileOpen = "file.open";
            static readonly string s_save = "file save";
            static string Title => "Open a file"; // A-01
        }
        static class Unmarked
        {
            const string FileOpen = "file.open"; // A-01
        }
        """);

    [Fact]
    public void P12_an_identifier_of_the_platform_is_technical() => product.Check("""
        class Checked
        {
            static readonly Guid s_folder = new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641");
            static object Of() => System.Runtime.InteropServices.NativeLibrary.Load("kernel32.dll");
        }
        """);

    [Fact]
    public void P13_the_name_of_an_encoding_or_a_culture_is_technical() => product.Check("""
        class Checked
        {
            static object Of(int which) => which switch
            {
                1 => Encoding.GetEncoding("windows-1250"),
                2 => CultureInfo.GetCultureInfo("cs-CZ"),
                3 => TimeZoneInfo.FindSystemTimeZoneById("Central Europe Standard Time"),
                _ => System.Security.Cryptography.HashAlgorithmName.FromOid("sha256 digest"),
            };
        }
        """);

    [Fact]
    public void P14_a_name_of_a_file_format_is_technical() => product.Check("""
        class Checked
        {
            [FormatIdentifiers] static readonly string[] s_sections = ["PROGBITS", "SYMTAB"];
            [FormatIdentifiers] static string Machine(int id) => id switch { 3 => "Intel 80386", _ => "" };
            static string Unmarked(int id) => id switch { 3 => "Intel 80386", _ => "" }; // A-01
        }
        """);

    [Fact]
    public void P15_attribute_and_permission_letters_are_technical() => product.Check("""
        class Checked
        {
            static string Of(int which) => which switch
            {
                1 => "RHSACELPO",
                2 => "drwxr-xr-x",
                3 => "rwx",
                _ => "rwxbox", // A-01
            };
        }
        """);

    [Fact]
    public void P16_a_string_that_is_declared_technical_is_technical() => product.Check("""
        class Checked
        {
            [Technical] string Scheme { get; set; } = "a scheme";
            [Technical] string _mode = "fast mode";
            static void Set([Technical] string key, string title) { }
            [return: Technical] static string Token() => "the token";
            void Of()
            {
                Scheme = "another scheme";
                _mode = "slow mode";
                Set("last folder", "Last folder"); // A-01
                SampleMsg.VersionIs("beta two");
                SampleMsg.NameWasCopied("beta two"); // A-01
            }
        }
        """);

    [Fact]
    public void P17_a_stored_form_is_technical() => product.Check("""
        class Checked
        {
            static string Of(int count)
            {
                // l10n: stored-form (the journal keeps English)
                string line = $"copied {count} files";
                return line + "and more"; // A-01
            }
        }
        """);

    [Fact]
    public void P18_the_tags_of_the_Size_column_are_technical() => product.Check("""
        class Checked
        {
            static string Of(int kind) => kind switch { 1 => "<UP>", 2 => "<DIR>", 3 => "<LINK>", 4 => "<SHARE>", _ => "<KEY>" };
            static string Other => "<OLD>"; // A-01
        }
        """);

    [Fact]
    public void P19_the_terminals_date_columns_are_technical()
    {
        const string code = """
            class Checked
            {
                static string[] Patterns => ["MMM dd HH:mm", "MMM dd  yyyy", "MMM dd", "yyyy"];
            }
            """;
        string path = product.Write("LocalTerminalSession.Facts.cs", code, ProductFixture.Terminal);
        Assert.DoesNotContain(product.Run("check", "--all").Findings, f => f.File == path);
        product.Remove("LocalTerminalSession.Facts.cs", ProductFixture.Terminal);
        product.Check(code.Replace("];", "]; // A-01", StringComparison.Ordinal), ProductFixture.Terminal);
    }

    [Fact]
    public void Marker_covers_its_statement_alone() => product.Check("""
        class Checked
        {
            static void Of(TextBlock block)
            {
                // l10n: technical (another program's literal)
                block.Text = "open file";
                block.Text = "open file"; // l10n: technical (another program's literal)
                // What the other program expects.
                // l10n: technical (another program's literal)
                // It is not translated there.
                block.Text = "open file";
                block.Text = "open file"; // A-01
                // l10n: technical (another program's literal)
                if (block.Text == null)
                {
                    block.Text = "open file"; // A-01
                }
            }
            // l10n: technical (another program's literal)
            const string Command = "open file";
            // l10n: pending (removed by L-B9)
            static string Helper(int count)
            {
                return count == 1 ? "one file" : "many files";
            }
        }
        """);

    [Fact]
    public void Marker_kinds_are_counted()
    {
        string path = product.Write("Checked.cs", """
            class Checked
            {
                static void Of(TextBlock block, string word)
                {
                    // l10n: technical (another program's literal)
                    block.Text = "open file";
                    // l10n: stored-form (the journal keeps English)
                    block.Text = "open file";
                    // l10n: same-process (both sides are rendered here)
                    bool same = SampleMsg.CopyStarted == word;
                }
                // l10n: pending (removed by L-B9)
                static string Helper() => "open file";
            }
            """);
        try
        {
            var run = product.Run("check", "--markers", "--counts", product.Files.Full("counts.json"));

            Assert.Equal(["technical: another program's literal", "stored-form: the journal keeps English", "same-process: both sides are rendered here", "pending: removed by L-B9"],
                run.Findings.Where(f => f.File == path).Select(f => f.Message));
            Assert.Contains("FileCat.App: 0 findings, 4 exemptions (pending 1, same-process 1, stored-form 1, technical 1)", run.Output);
            Assert.Equal((0, 4), product.CountsOf("counts.json", ProductFixture.App));
        }
        finally
        {
            product.Remove("Checked.cs");
        }
    }

    [Fact]
    public void Exempting_attributes_are_counted()
    {
        product.Write("Checked.cs", """
            [Tokens] static class Checked { const string Open = "file.open"; }
            class Other
            {
                [Technical] string _mode = "fast mode";
                [FormatIdentifiers] static readonly string[] s_sections = ["PROGBITS"];
                static void Set([Technical] string key, [DisplayText] string title) { }
            }
            """);
        try
        {
            product.Run("check", "--counts", product.Files.Full("counts.json"));

            Assert.Equal((0, 4), product.CountsOf("counts.json", ProductFixture.App));
        }
        finally
        {
            product.Remove("Checked.cs");
        }
    }

    [Fact]
    public void File_marker_covers_the_file() => product.Check("""
        // l10n-file: technical (a tool for developers)
        class Checked
        {
            static string Of(int count) => count == 1 ? "one file" : $"{count} files";
        }
        """);

    [Fact]
    public void Marker_that_says_too_little_is_an_error()
    {
        product.Check("""
            class Checked
            {
                // l10n: technical (a reason) // L10N-MARK
                static string First => "open file"; // A-01
                // l10n: private (not one of the kinds) // L10N-MARK
                static string Second => "open file"; // A-01
                // l10n: technical // L10N-MARK
                static string Third => "open file"; // A-01
            }
            """);
        Assert.Equal(1, Checked("// l10n: technical (too short)\nclass Checked;").ExitCode);
        Assert.Equal(0, Checked("// l10n: technical (three words now)\nclass Checked;").ExitCode);
        Assert.Equal(1, Checked(string.Concat(Enumerable.Repeat("//\n", 9)) + "// l10n-file: technical (below the tenth line)\nclass Checked;").ExitCode);
        Assert.Equal(1, Checked("// l10n-file: stored-form (only technical covers files)\nclass Checked;").ExitCode);
    }

    [Fact]
    public void Project_without_compiler_arguments_is_an_error()
    {
        using var other = new ProductFixture();
        const string arguments = "src/FileCat.App/obj/Release/net10.0/l10n/csc.rsp";
        Assert.Equal(0, other.Run("check").ExitCode);

        string source = other.Files.Full("src/FileCat.App/Stubs.cs");
        File.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddMinutes(1));
        var newer = Assert.Single(other.Run("check").Findings);
        Assert.Equal(("src/FileCat.App/Stubs.cs", "L10N-BUILD"), (newer.File, newer.Rule));
        Assert.StartsWith("the file is newer than the compiler arguments of its project; build the solution", newer.Message, StringComparison.Ordinal);
        File.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddMinutes(-1));

        other.Files.Write("src/FileCat.App/Left.cs", "class Left;");
        File.SetLastWriteTimeUtc(other.Files.Full("src/FileCat.App/Left.cs"), DateTime.UtcNow.AddMinutes(-1));
        var uncompiled = Assert.Single(other.Run("check").Findings);
        Assert.Equal(("src/FileCat.App/Left.cs", "L10N-BUILD"), (uncompiled.File, uncompiled.Rule));
        File.Delete(other.Files.Full("src/FileCat.App/Left.cs"));

        File.Delete(other.Files.Full(arguments));
        var run = other.Run("check");
        var missing = Assert.Single(run.Findings);
        Assert.Equal((1, "src/FileCat.App/FileCat.App.csproj", "L10N-BUILD"), (run.ExitCode, missing.File, missing.Rule));
        Assert.StartsWith("there are no compiler arguments at " + arguments, missing.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Counts_come_from_the_compiler_arguments_file()
    {
        using var other = new ProductFixture();
        other.Write("Viewer.cs", """
            class Viewer
            {
                static string Title => "The viewer";
            #if DEBUG
                static string Hint => "Only in a debug build";
            #endif
            }
            """);
        string first = other.Files.Full("first.json"), second = other.Files.Full("second.json");
        Assert.Equal(0, other.Run("check", "--counts", first).ExitCode);
        other.Build();
        Assert.Equal(0, other.Run("check", "--counts", second).ExitCode);
        Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(second));
        Assert.Equal((1, 0), other.CountsOf("first.json", ProductFixture.App));

        other.Build(configuration: "Debug");
        var refused = Assert.Single(other.Run("check", "--counts", second).Findings);
        Assert.Equal("L10N-BUILD", refused.Rule);
        Assert.StartsWith("the first line is “# Configuration=Debug”, not “# Configuration=Release”", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Non_CSharp_scanners_read_AXAML() => Assert.Equal(["A-10 2 Panel options", "A-10 2 Help for the panel", "A-10 3 Copy", "A-10 8 Increase", "A-10 9 Reset"], product.TextsIn("src/FileCat.App/Panel.axaml", """
        <Window xmlns="https://github.com/avaloniaui" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Name="Panel"
                Title="Panel options" ToolTip.Tip="{Binding Tip}" AutomationProperties.HelpText="Help for the panel">
          <Button Content="Copy" Classes="wide one" />
          <Button Content="✕" />
          <!-- l10n: technical (the product's own name) -->
          <TextBlock Text="FileCat" />
          <Style Selector="Button"><Setter Property="Background" Value="Red" />
          <Setter Property="AutomationProperties.Name" Value="Increase" />
          <Setter Property="(fc:ToolTip.Tip)" Value="Reset" /></Style>
        </Window>
        """));

    [Fact]
    public void Non_CSharp_scanners_read_native_sources()
    {
        const string source = """
            #include "a file.h"
            // fprintf(stderr, "a comment only");
            static const char *title = "not shown here";
            void run(void) {
                fprintf(stderr, "cannot open "
                                "the folder %s\n", title);
                MessageBoxW(NULL, L"FileCat could not start.", L"FileCat", MB_OK);
                fprintf(stderr, "%s\n", title);
                /* l10n: technical (read by another program) */
                fprintf(stderr, "ready to serve");
            }
            """;
        Assert.Equal([@"A-11 5 cannot open the folder %s\n", "A-11 7 FileCat could not start."], product.TextsIn("src/FileCat.App/launcher.c", source));
        Assert.Empty(product.TextsIn("src/FileCat.App/launcher.c", "/* l10n-file: technical (stays English by the plan) */\n" + source));
    }

    [Fact]
    public void Non_CSharp_scanners_read_installer_scripts() => Assert.Equal(
        ["A-11 4 Create a desktop shortcut", "A-11 6 Start FileCat now", "A-11 8 FileCat is already installed.", "A-11 11 Setup cannot continue."],
        product.TextsIn("eng/installer/FileCat.iss", """
            [Setup]
            AppComments=A file manager
            [Tasks]
            Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "{cm:AdditionalIcons}"
            [Run]
            Filename: "{app}\FileCat.exe"; Description: "Start FileCat now"; Flags: nowait
            [Messages]
            AlreadyInstalled=FileCat is already installed.
            [Code]
            { a comment that says nothing to people }
            begin MsgBox('Setup cannot continue.', mbError, MB_OK); RegQueryStringValue(HKLM, 'key', 'x', s); end;
            """));

    [Fact]
    public void A_marker_in_an_installer_script_stands_before_its_statement() => Assert.Equal(["A-11 9 Setup cannot go on."], product.TextsIn("eng/installer/FileCat.iss", """
        [Code]
        begin
          try
            // l10n: technical (a line of the log)
            Log('Checked all of the files');
          except
            // l10n: technical (a line of the log)
            Log('Could not check the files');
            MsgBox('Setup cannot go on.', mbError, MB_OK);
          end;
        end;
        """));

    [Fact]
    public void Non_CSharp_scanners_read_the_files_of_the_system()
    {
        const string metainfo = """
            <component>
              <name>FileCat</name>
              <summary>A file manager</summary>
              <description><p>Two panels side by side.</p></description>
            </component>
            """;
        Assert.Equal(["A-11 3 A file manager", "A-11 4 Two panels side by side."], product.TextsIn("eng/linux/filecat.metainfo.xml", metainfo));
        Assert.Equal(["A-11 3 Change permissions", "A-11 4 Authentication is needed."], product.TextsIn("src/FileCat.App/filecat.policy", """
            <policyconfig>
              <action id="org.filecat.change">
                <description>Change permissions</description>
                <message>Authentication is needed.</message>
              </action>
            </policyconfig>
            """));
        Assert.Equal(["A-11 4 File manager", "A-11 5 Manages files"], product.TextsIn("eng/package.sh", """
            #!/bin/sh
            cat > filecat.desktop <<DESKTOP
            Name=FileCat
            GenericName=File manager
            Comment=Manages files
            DESKTOP
            """));
        Assert.Equal(["A-11 2 A file manager"], product.TextsIn("eng/winget/New-FileCatManifest.ps1", "PackageName: FileCat\nShortDescription: A file manager\n"));

        using var template = product.With("templates", "eng/linux/filecat.metainfo.xml");
        Assert.Empty(product.TextsIn("eng/linux/filecat.metainfo.xml", metainfo));
    }

    private ToolRun Checked(string code)
    {
        product.Write("Checked.cs", code);
        var run = product.Run("check");
        product.Remove("Checked.cs");
        return run;
    }
}
