using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FileCat.App.Messages;
using FileCat.Core.Localization;
using FileCat.Interactions;
using FileCat.App.Services;
using FileCat.Core.Diagnostics;
using FileCat.Core.Jobs;
using FileCat.Core.State;
using FileCat.Remote.Sftp;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.ViewModels;

/// <summary>
/// SFTP connections (P6, plan §14.1): saved profiles without secrets, explicit host-key decisions, and prompts for
/// passwords, passphrases, and keyboard-interactive codes. Connecting happens on background threads; their questions
/// come here through the dispatcher.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Answers connection questions with this window's dialogs.</summary>
    private sealed class WindowInteraction(MainViewModel vm) : IRemoteInteraction
    {
        public bool AsksNow => !vm.QuietConnect;

        public HostKeyDecision DecideHostKey(RemoteProfile profile, HostKeyCheck check) =>
            OnUi(new ProviderTrustRequest(ProviderTrustKind.SshHostKey, profile.Display, Changed: check.Status == HostKeyStatus.Changed),
                () => vm.DecideHostKeyAsync(profile, check), HostKeyDecision.Reject);

        public SecretAnswer? AskSecret(RemoteProfile profile, SecretRequest request) =>
            OnUi(new ProviderSecretRequest(request.Passphrase ? ProviderSecretKind.SshKeyPassphrase : ProviderSecretKind.RemotePassword,
                    profile.Display, Retry: request.Retry, CanSave: request.CanSave),
                () => vm.AskSecretAsync(profile, request), null);

        public IReadOnlyList<string>? AnswerPrompts(RemoteProfile profile, string instruction, IReadOnlyList<(string Prompt, bool Echo)> prompts) =>
            OnUi(new ProviderSecretRequest(ProviderSecretKind.KeyboardInteractive, profile.Display),
                () => vm.AnswerPromptsAsync(profile, instruction, prompts), null);

        public HostKeyDecision DecideCertificate(RemoteProfile profile, FileCat.Remote.Ftp.CertificateCheck check) =>
            OnUi(new ProviderTrustRequest(ProviderTrustKind.TlsCertificate, profile.Display,
                    Changed: check.Status == FileCat.Remote.Ftp.CertificateStatus.Changed),
                () => vm.DecideCertificateAsync(profile, check), HostKeyDecision.Reject);

        public bool AllowUnencrypted(RemoteProfile profile) =>
            OnUi(new ProviderTrustRequest(ProviderTrustKind.UnencryptedFtp, profile.Display),
                () => vm.AllowUnencryptedAsync(profile), false);

        public void Inform(RemoteProfile profile, LocalizedText message) => Dispatcher.UIThread.Post(() => vm.Notify(message, isError: true));

        private T OnUi<T>(ProviderPromptRequest request, Func<Task<T>> ask, T refused)
        {
            // Tabs restored at startup never open questions nobody asked for. A stopped host or a question arriving
            // on the UI thread cannot borrow that thread to wait for its own dialog.
            var answer = ProviderPromptGate.Ask(request, !vm.QuietConnect, Dispatcher.UIThread.CheckAccess(),
                () => !vm.Services.Io.IsStopped,
                () => Dispatcher.UIThread.InvokeAsync(ask).GetAwaiter().GetResult(), refused);
            if (answer.Disposition == ProviderPromptDisposition.Deferred)
                throw Fault.New<PromptDeferredException>(SftpMsg.NotConnectedYetText());
            if (!answer.Presented && Dispatcher.UIThread.CheckAccess())
            {
                AppLog.Warn("A connection question was asked on the UI thread and refused.");
            }
            return answer.Value;
        }
    }

    private void AttachRemoteInteraction()
    {
        Services.Sftp.Interaction = new WindowInteraction(this);
        // SMB sign-in on Linux (D-54); macOS asks in its own dialog, Windows through its networking prompt.
        if (Services.Providers.IsRegistered(Core.Resources.Schemes.Network) &&
            Services.Providers.For(new Core.Resources.Location(Core.Resources.Schemes.Network, string.Empty)) is Core.Network.UnixNetworkProvider network)
            network.SignIn = (server, share, why) => Dispatcher.UIThread.InvokeAsync(() => AskNetworkSignInAsync(server, share, why));
    }

    /// <summary>A user name, an optional domain or workgroup, and a password for an SMB server or share (Linux).</summary>
    internal async Task<Core.Network.NetworkCredentials?> AskNetworkSignInAsync(string server, string? share, string why)
    {
        // Tabs restored at start never ask: the user opens them again when they want to sign in.
        if (QuietConnect) return null;
        var user = new TextBox { MinWidth = 320, Text = Environment.UserName };
        var domain = new TextBox { MinWidth = 320, PlaceholderText = SftpMsg.WorkgroupOptional("WORKGROUP") };
        var password = new TextBox { MinWidth = 320, PasswordChar = '•' };
        Avalonia.Automation.AutomationProperties.SetName(user, SftpMsg.UserName);
        Avalonia.Automation.AutomationProperties.SetName(domain, SftpMsg.DomainOrWorkgroup);
        Avalonia.Automation.AutomationProperties.SetName(password, SftpMsg.Password);
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Para(share is null ? SftpMsg.SignInToServer(server) : SftpMsg.SignInToShare(share, server)));
        body.Children.Add(Para(why, "muted"));
        body.Children.Add(Para(SftpMsg.UserName));
        body.Children.Add(user);
        body.Children.Add(Para(SftpMsg.DomainOrWorkgroup));
        body.Children.Add(domain);
        body.Children.Add(Para(SftpMsg.Password));
        body.Children.Add(password);
        var answer = await Dialogs.ShowCustomAsync(SftpMsg.SignInTitle, body,
            [new DialogButton(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new DialogButton(SftpMsg.SignIn, "ok", IsDefault: true)], password);
        if (answer as string != "ok" || string.IsNullOrWhiteSpace(user.Text)) return null;
        return new Core.Network.NetworkCredentials(user.Text.Trim(), string.IsNullOrWhiteSpace(domain.Text) ? null : domain.Text.Trim(), password.Text ?? "");
    }

    /// <summary>
    /// True from startup until the user's first key press, click, or command: connections that need a question fail
    /// with a hint instead of asking, and the system's password store is not asked to unlock.
    /// </summary>
    public bool QuietConnect { get; set; }

    private static TextBlock Para([DisplayText] string text, [Technical] string? style = null)
    {
        var t = new TextBlock { HorizontalAlignment = HorizontalAlignment.Left, Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 600 };
        if (style is not null) t.Classes.Add(style);
        return t;
    }

    // l10n: technical (names of font families)
    private static TextBlock Mono(string text) =>
        new() { Text = text, FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace"), TextWrapping = TextWrapping.Wrap, MaxWidth = 600 };

    internal async Task<HostKeyDecision> DecideHostKeyAsync(RemoteProfile profile, HostKeyCheck check)
    {
        string server = profile.Host + (profile.Port == 22 ? "" : ":" + profile.Port);
        string type = check.KeyType.Replace("ssh-", "").ToUpperInvariant();
        if (check.Status == HostKeyStatus.Changed)
        {
            var body = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    Para(SftpMsg.KeyChanged(server), "error"),
                    Para(check.Source is { } src ? SftpMsg.RememberedKeyIn(PathValue.Local(src)) : SftpMsg.RememberedKey),
                    Mono(check.KnownFingerprint ?? "?"),
                    Para(SftpMsg.OfferedKey(type)),
                    Mono(check.Fingerprint),
                    Para(SftpMsg.ConfirmNewKey),
                },
            };
            var answer = await Dialogs.ShowCustomAsync(SftpMsg.KeyChangedTitle, body,
                [new DialogButton(DialogContractsMsg.Cancel, "cancel", IsDefault: true, IsCancel: true), new DialogButton(SftpMsg.ReplaceKeyAndConnect, "replace", IsDanger: true)]);
            return answer as string == "replace" ? HostKeyDecision.AcceptAndRemember : HostKeyDecision.Reject;
        }
        var first = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Para(check.OtherTypesKnown
                    ? SftpMsg.OtherKeyKnown(server, type) : SftpMsg.FirstConnection(server, type)),
                Mono(check.Fingerprint),
                Para(SftpMsg.CompareFingerprint("ssh-keygen -lf"), "muted"),
            },
        };
        var decision = await Dialogs.ShowCustomAsync(SftpMsg.NewKeyTitle, first,
        [
            new DialogButton(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new DialogButton(SftpMsg.ConnectOnce, "once"),
            new DialogButton(SftpMsg.TrustAndConnect, "trust", IsDefault: true),
        ]);
        return (decision as string) switch
        {
            "trust" => HostKeyDecision.AcceptAndRemember,
            "once" => HostKeyDecision.AcceptOnce,
            _ => HostKeyDecision.Reject,
        };
    }

    /// <summary>An FTPS certificate the OS does not accept: its problems and fingerprint; Cancel by default.</summary>
    internal async Task<HostKeyDecision> DecideCertificateAsync(RemoteProfile profile, FileCat.Remote.Ftp.CertificateCheck check)
    {
        var c = check.Certificate;
        string server = profile.Host + (profile.Port == RemoteProtocols.DefaultPort(profile.Protocol) ? "" : ":" + profile.Port);
        var body = new StackPanel { Spacing = 8 };
        bool changed = check.Status == FileCat.Remote.Ftp.CertificateStatus.Changed;
        if (changed)
        {
            body.Children.Add(Para(SftpMsg.CertificateChanged(server), "error"));
            body.Children.Add(Para(SftpMsg.TrustedFingerprint("SHA-256")));
            body.Children.Add(Mono(check.PinnedSha256 ?? "?"));
            body.Children.Add(Para(SftpMsg.OfferedFingerprint("SHA-256")));
        }
        else
        {
            body.Children.Add(Para(SftpMsg.CertificateNotVerified(server)));
            foreach (var problem in c.Problems) body.Children.Add(Para(Fmt.Bullets([problem])));
            body.Children.Add(Para(SftpMsg.CertificateFingerprint("SHA-256")));
        }
        body.Children.Add(Mono(c.Sha256));
        body.Children.Add(Para(SftpMsg.CertificateFacts(c.Subject, c.Issuer, c.NotBeforeUtc.ToLocalTime(), c.NotAfterUtc.ToLocalTime()), "muted"));
        body.Children.Add(Para(SftpMsg.TrustOnlyIfMatching, "muted"));
        var answer = await Dialogs.ShowCustomAsync(changed ? SftpMsg.CertificateChangedTitle : SftpMsg.CertificateUnverifiedTitle, body,
        [
            new DialogButton(DialogContractsMsg.Cancel, "cancel", IsDefault: true, IsCancel: true), new DialogButton(SftpMsg.ConnectOnce, "once"),
            new DialogButton(changed ? SftpMsg.TrustNewCertificate : SftpMsg.TrustCertificate, "trust", IsDanger: changed),
        ]);
        return (answer as string) switch
        {
            "trust" => HostKeyDecision.AcceptAndRemember,
            "once" => HostKeyDecision.AcceptOnce,
            _ => HostKeyDecision.Reject,
        };
    }

    /// <summary>Unencrypted FTP to a server typed as ftp://: an explicit choice, asked once per session.</summary>
    internal async Task<bool> AllowUnencryptedAsync(RemoteProfile profile) =>
        await Dialogs.ConfirmAsync(SftpMsg.UnencryptedTitle, SftpMsg.UnencryptedWarning(profile.Host), SftpMsg.ConnectUnencrypted, danger: true);

    /// <summary>
    /// Where saved passwords go, named alike in the connection dialog and the password prompt (the prompt said "the system
    /// keychain" on Linux, where the dialog had said "the desktop keyring").
    /// </summary>
    internal static SecretStoreKind SecretStoreOf(HostSystem host) => host switch
    {
        HostSystem.Windows => SecretStoreKind.PasswordStore,
        HostSystem.MacOS => SecretStoreKind.Keychain,
        _ => SecretStoreKind.DesktopKeyring,
    };

    internal async Task<SecretAnswer?> AskSecretAsync(RemoteProfile profile, SecretRequest request)
    {
        string what = request.Passphrase ? SftpMsg.KeyPassphrase : SftpMsg.Password;
        var box = new TextBox { PasswordChar = '•', MinWidth = 320 };
        Avalonia.Automation.AutomationProperties.SetName(box, what);
        var save = new CheckBox
        {
            Content = SftpMsg.SaveSecretIn(SecretStoreOf(Loc.Host)),
            IsChecked = profile.SaveSecret && !profile.Temporary,
            IsVisible = request.CanSave && !profile.Temporary,
        };
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Para(request.Passphrase
            ? SftpMsg.KeyFileNeedsPassphrase(Path.GetFileName(profile.KeyFile) ?? "", profile.Display) : SftpMsg.SignInToServer(profile.Display)));
        if (request.SavedProblem is { } problem)
        {
            body.Children.Add(Para(problem, "warning"));
            Avalonia.Automation.AutomationProperties.SetHelpText(box, problem);
        }
        if (request.Retry) body.Children.Add(Para(request.Passphrase ? SftpMsg.PassphraseRefused : SftpMsg.PasswordRefused, "error"));
        body.Children.Add(box);
        body.Children.Add(save);
        var answer = await Dialogs.ShowCustomAsync(what, body,
            [new DialogButton(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new DialogButton(DialogContractsMsg.Connect, "ok", IsDefault: true)], box);
        return answer as string == "ok" ? new SecretAnswer(box.Text ?? "", save.IsVisible && save.IsChecked == true) : null;
    }

    internal async Task<IReadOnlyList<string>?> AnswerPromptsAsync(RemoteProfile profile, string instruction, IReadOnlyList<(string Prompt, bool Echo)> prompts)
    {
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Para(instruction.Trim().Length > 0 ? instruction.Trim() : SftpMsg.ServerAsks(profile.Display)));
        var boxes = new List<TextBox>();
        foreach (var (prompt, echo) in prompts)
        {
            var box = new TextBox { MinWidth = 320, PasswordChar = echo ? '\0' : '•' };
            Avalonia.Automation.AutomationProperties.SetName(box, prompt.Trim().TrimEnd(':'));
            body.Children.Add(Para(prompt.Trim()));
            body.Children.Add(box);
            boxes.Add(box);
        }
        var answer = await Dialogs.ShowCustomAsync(SftpMsg.SignInToTitle(profile.Host), body,
            [new DialogButton(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new DialogButton(DialogContractsMsg.Continue, "ok", IsDefault: true)], boxes.FirstOrDefault());
        return answer as string == "ok" ? boxes.Select(b => b.Text ?? "").ToList() : null;
    }

    // ---- Commands ----------------------------------------------------------------------------------------

    /// <summary>Saved connections first; Enter connects, Shift+Enter edits, Delete removes (after asking).</summary>
    private async Task ConnectSftpAsync(PanelViewModel? panel = null)
    {
        // A snapshot: the chooser reports indexes into the list it was shown.
        var saved = Services.Settings.RemoteProfiles.ToList();
        if (saved.Count == 0)
        {
            await EditSftpConnectionAsync(null, panel);
            return;
        }
        var items = saved.Select(p => new ChoiceItem(p.Name.Length > 0 ? p.Name : p.Display,
            Fmt.Parts(RemoteProtocols.Describe(p.Protocol), LocalizedText.Foreign(p.Display), p.InitialPath is { Length: > 0 } start ? LocalizedText.Foreign(start) : null))).ToList();
        items.Add(new ChoiceItem(SftpMsg.NewConnectionEntry, SftpMsg.NewConnectionDetail));
        var r = await Dialogs.ChooseAsync(new ChoiceOptions(SftpMsg.ConnectTitle, items)
        {
            Hint = SftpMsg.ConnectHint(),
            AllowDelete = true,
        });
        var removed = r.Deleted.Where(i => i < saved.Count).Select(i => saved[i]).ToList();
        if (removed.Count > 0 && await Dialogs.ConfirmAsync(SftpMsg.RemoveTitle, Fmt.Sentences(
                    SftpMsg.RemoveQuestionText(removed.Count, Fmt.List(removed.Select(p => DialogText.WholeName(p.Name)), ListKind.Plain)), SftpMsg.ServerKeysStayText),
                DialogContractsMsg.Remove, danger: true))
        {
            foreach (var p in removed)
            {
                Services.Sftp.ForgetSecret(p);
                Services.Sftp.Disconnect(p.Id);
                Services.Settings.RemoteProfiles.Remove(p);
            }
            Services.SaveSettings();
        }
        if (r.Index < 0) return;
        if (r.Index == saved.Count)
        {
            await EditSftpConnectionAsync(null, panel);
            return;
        }
        var profile = saved[r.Index];
        if (!Services.Settings.RemoteProfiles.Contains(profile)) return;
        if (r.Alternate) await EditSftpConnectionAsync(profile, panel);
        else OpenSftp(profile, panel);
    }

    private void OpenSftp(RemoteProfile profile, PanelViewModel? panel)
    {
        var target = panel ?? Workspace.ActivePanel;
        target?.ActiveTab?.Navigate(SftpProvider.At(profile, profile.InitialPath));
        if (target is not null) Workspace.Activate(target);
        View.FocusActivePanel();
    }

    /// <summary>New or edited connection. Changing where a saved password goes (server, port, user) forgets it.</summary>
    private async Task EditSftpConnectionAsync(RemoteProfile? existing, PanelViewModel? panel)
    {
        TextBox Box(string? text, string accessibleName, double width = 260)
        {
            var box = new TextBox { Text = text ?? "", MinWidth = width };
            Avalonia.Automation.AutomationProperties.SetName(box, accessibleName);
            return box;
        }
        var name = Box(existing?.Name, SftpMsg.ConnectionName);
        var host = Box(existing?.Host, SftpMsg.Server);
        string[] protocols = [RemoteProtocols.Sftp, RemoteProtocols.FtpExplicitTls, RemoteProtocols.FtpImplicitTls, RemoteProtocols.Ftp];
        var protocol = new ComboBox
        {
            ItemsSource = new[] { SftpMsg.ProtocolSftp, SftpMsg.ProtocolExplicitTls, SftpMsg.ProtocolImplicitTls, SftpMsg.ProtocolPlainFtp },
            MinWidth = 360,
            SelectedIndex = Math.Max(0, Array.IndexOf(protocols, existing?.Protocol ?? RemoteProtocols.Sftp)),
        };
        Avalonia.Automation.AutomationProperties.SetName(protocol, SftpMsg.Protocol);
        string Protocol() => protocols[Math.Max(0, protocol.SelectedIndex)];
        var plainWarning = Para(SftpMsg.PlainFtpWarning, "warning");
        var port = Box((existing?.Port ?? 22).ToString(System.Globalization.CultureInfo.InvariantCulture), SftpMsg.Port, 70);
        var user = Box(existing?.User ?? Environment.UserName, SftpMsg.UserName, 160);
        var auth = new ComboBox { ItemsSource = new[] { SftpMsg.Password, SftpMsg.AuthKeyFile, SftpMsg.AuthInteractive, SftpMsg.AuthAgent }, MinWidth = 260 };
        Avalonia.Automation.AutomationProperties.SetName(auth, SftpMsg.SignInWith);
        auth.SelectedIndex = existing?.Auth switch { RemoteAuth.Key => 1, RemoteAuth.KeyboardInteractive => 2, RemoteAuth.Agent => 3, _ => 0 };
        var keyFile = Box(existing?.KeyFile ?? DefaultKeyFile(), SftpMsg.AuthKeyFile, 360);
        var browse = new Button { Content = SftpMsg.Browse };
        var keyRow = new WrapPanel { ItemSpacing = 8, LineSpacing = 4, Children = { keyFile, browse } };
        var folder = Box(existing?.InitialPath, SftpMsg.StartFolder, 360);
        folder.PlaceholderText = SftpMsg.HomeFolder;
        bool persistent = Services.Platform.Secrets.IsPersistent;
        var save = new CheckBox
        {
            Content = persistent
                ? SftpMsg.SavePasswordIn(SecretStoreOf(Loc.Host))
                : OperatingSystem.IsLinux() ? SftpMsg.NoDesktopKeyring : SftpMsg.NoSystemKeychain,
            IsChecked = persistent && existing?.SaveSecret == true,
            IsEnabled = persistent,
        };
        var problem = new TextBlock { HorizontalAlignment = HorizontalAlignment.Left, Classes = { "error" }, TextWrapping = TextWrapping.Wrap, MaxWidth = 600 };
        var authRow = new StackPanel { Spacing = 2, Children = { new TextBlock { Text = SftpMsg.SignInWithLabel }, auth } };
        void UpdateKey()
        {
            bool ftp = RemoteProtocols.IsFtp(Protocol());
            authRow.IsVisible = !ftp; // FTP signs in with a password (or anonymously)
            keyRow.IsVisible = !ftp && auth.SelectedIndex == 1;
            plainWarning.IsVisible = Protocol() == RemoteProtocols.Ftp;
        }
        auth.SelectionChanged += (_, _) => UpdateKey();
        string previousProtocol = Protocol();
        protocol.SelectionChanged += (_, _) =>
        {
            // The port follows the protocol unless the user chose a different one.
            if (port.Text == RemoteProtocols.DefaultPort(previousProtocol).ToString(System.Globalization.CultureInfo.InvariantCulture))
                // l10n: technical (a port number, as a person types it)
                port.Text = RemoteProtocols.DefaultPort(Protocol()).ToString(System.Globalization.CultureInfo.InvariantCulture);
            previousProtocol = Protocol();
            UpdateKey();
        };
        UpdateKey();
        browse.Click += async (_, _) =>
        {
            if (View.TopLevel is not { } top) return;
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = SftpMsg.AuthKeyFile, AllowMultiple = false });
            if (files.FirstOrDefault()?.TryGetLocalPath() is { } picked) keyFile.Text = picked;
        };
        LocalizedText? Validate()
        {
            if (string.IsNullOrWhiteSpace(host.Text)) return SftpMsg.EnterServerText;
            if (host.Text.Contains("://", StringComparison.Ordinal) || host.Text.Contains('/') || host.Text.Contains('@')) return SftpMsg.OnlyServerNameText;
            if (!int.TryParse(port.Text, out int p) || p is < 1 or > ushort.MaxValue) return SftpMsg.PortRangeText(1, ushort.MaxValue);
            if (string.IsNullOrWhiteSpace(user.Text)) return SftpMsg.EnterUserNameText;
            if (!RemoteProtocols.IsFtp(Protocol()) && auth.SelectedIndex == 1 && !File.Exists(keyFile.Text)) return SftpMsg.KeyFileMissingText;
            return null;
        }
        void Refresh()
        {
            problem.Text = Validate() ?? "";
            // Before a server is typed, naming one is the first step, not an error.
            bool first = string.IsNullOrWhiteSpace(host.Text);
            problem.Classes.Set("error", !first);
            problem.Classes.Set("muted", first);
        }
        foreach (var b in new[] { host, port, user, keyFile }) b.TextChanged += (_, _) => Refresh();
        auth.SelectionChanged += (_, _) => Refresh();
        Refresh();
        StackPanel Row(string label, Control control)
        {
            var row = new StackPanel { Spacing = 2 };
            row.Children.Add(new TextBlock { Text = label });
            row.Children.Add(control);
            return row;
        }
        var body = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Row(SftpMsg.NameLabel, name),
                Row(SftpMsg.ProtocolLabel, protocol),
                plainWarning,
                new WrapPanel { ItemSpacing = 8, LineSpacing = 4, Children = { Row(SftpMsg.ServerLabel, host), Row(SftpMsg.PortLabel, port), Row(SftpMsg.UserLabel, user) } },
                authRow,
                keyRow,
                Row(SftpMsg.StartFolderLabel, folder),
                save,
                problem,
            },
        };
        var answer = await Dialogs.ShowCustomAsync(existing is null ? SftpMsg.NewConnectionTitle : SftpMsg.EditConnectionTitle, body,
            [new DialogButton(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new DialogButton(DialogContractsMsg.Save, "save"), new DialogButton(DialogContractsMsg.Connect, "connect", IsDefault: true)], host,
            () => Validate() is null);
        if (answer as string is not ("save" or "connect") || Validate() is not null) return;

        var profile = existing ?? new RemoteProfile();
        string newHost = host.Text!.Trim(), newUser = user.Text!.Trim();
        int newPort = int.Parse(port.Text!, System.Globalization.CultureInfo.InvariantCulture);
        // A saved password belongs to one server, user, and protocol: never send it anywhere else.
        if (existing is not null && (!string.Equals(existing.Host, newHost, StringComparison.OrdinalIgnoreCase) || existing.Port != newPort || existing.User != newUser ||
                                     existing.Protocol != Protocol()))
        {
            Services.Sftp.ForgetSecret(existing);
            existing.SaveSecret = false;
        }
        profile.Name = string.IsNullOrWhiteSpace(name.Text) ? $"{newUser}@{newHost}" : name.Text.Trim();
        profile.Host = newHost;
        profile.Port = newPort;
        profile.User = newUser;
        profile.Protocol = Protocol();
        // Chosen here with the warning in view: connecting does not ask again.
        profile.PlainTextAccepted = profile.Protocol == RemoteProtocols.Ftp;
        profile.Auth = RemoteProtocols.IsFtp(profile.Protocol) ? RemoteAuth.Password : auth.SelectedIndex switch { 1 => RemoteAuth.Key, 2 => RemoteAuth.KeyboardInteractive, 3 => RemoteAuth.Agent, _ => RemoteAuth.Password };
        profile.KeyFile = profile.Auth == RemoteAuth.Key ? keyFile.Text!.Trim() : null;
        profile.InitialPath = string.IsNullOrWhiteSpace(folder.Text) ? null : folder.Text.Trim();
        bool keep = save.IsChecked == true && persistent;
        if (!keep && profile.SaveSecret) Services.Sftp.ForgetSecret(profile);
        profile.SaveSecret = keep;
        profile.Temporary = false;
        if (existing is null) Services.Settings.RemoteProfiles.Add(profile);
        Services.Sftp.Disconnect(profile.Id);
        Services.SaveSettings();
        if (answer as string == "connect") OpenSftp(profile, panel);
        else Notify(SftpMsg.SavedText(profile.Name));
    }

    private static string? DefaultKeyFile()
    {
        string ssh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
        // l10n: technical (the names that ssh-keygen gives key files)
        return new[] { "id_ed25519", "id_ecdsa", "id_rsa" }.Select(n => Path.Combine(ssh, n)).FirstOrDefault(File.Exists);
    }

    // ---- Operations on a server ------------------------------------------------------------------------------

    /// <summary>Why a name cannot be used here, judged by the server's rules and the folder as listed.</summary>
    private static LocalizedText? ValidateRemoteName(TabViewModel tab, string name, string? current)
    {
        if (name.Length == 0) return OperationsMsg.NameCannotBeEmptyText;
        if (RemotePath.ProblemWithName(name) is not null) return SftpMsg.BadServerNameText;
        if (name == current) return null;
        for (int i = 0; i < tab.Listing.VisibleCount; i++)
        {
            if (tab.Listing.GetVisible(i).Name == name) return SftpMsg.NameExistsText;
        }
        return null;
    }

    private async Task RenameRemoteAsync(TabViewModel tab, Core.Resources.EntryData focused)
    {
        var item = tab.Listing.GetItemRef(tab.Listing.FocusedStoreIndex);
        var newName = await View.RenameInlineAsync(new PromptOptions(OperationsMsg.RenameTitle, OperationsMsg.NewNameFor(focused.Name))
        {
            Text = focused.Name,
            SelectStem = !focused.IsContainer,
            Validate = n => ValidateRemoteName(tab, n, focused.Name),
            ConfirmText = DialogContractsMsg.Rename,
        });
        if (newName is null || newName == focused.Name) return;
        var job = Services.Jobs.Submit(new Core.Jobs.JobRequest { Kind = Core.Jobs.JobKind.Rename, Sources = [item], NewName = newName });
        Track(job, tab);
        _focusAfter[job] = newName;
    }

    private async Task CreateRemoteFolderAsync(TabViewModel tab, Location folder)
    {
        var r = await Dialogs.PromptAsync(new PromptOptions(OperationsMsg.CreateFolderTitle, SftpMsg.FolderName)
        {
            Validate = n => ValidateRemoteName(tab, n.Trim(), null),
            ConfirmText = DialogContractsMsg.Create,
        });
        if (r is null) return;
        var job = Services.Jobs.Submit(new Core.Jobs.JobRequest { Kind = Core.Jobs.JobKind.CreateDirectory, Destination = folder, NewName = r.Text.Trim() });
        Track(job, tab);
        _focusAfter[job] = r.Text.Trim();
    }

    /// <summary>Servers have no Recycle Bin: F8 and Shift+F8 both delete permanently, after one explicit confirmation.</summary>
    private async Task DeleteRemoteAsync(TabViewModel tab, IReadOnlyList<Core.Resources.ItemRef> items, LocalizedText summary)
    {
        // The server by its short name: a whole address is one long unbreakable word in wrapped dialog text.
        bool device = tab.Location!.Scheme == Core.Resources.Schemes.Mtp;
        var server = device ? DialogText.WholeName(Services.Providers.For(tab.Location).GetDisplayName(tab.Location.WithPath(string.Empty)))
            : tab.Location.Session is { } id && Services.FindRemoteProfile(id) is { } profile ? DialogText.WholeName(profile.Display) : SftpMsg.TheServerText;
        if (!await Dialogs.ConfirmAsync(SftpMsg.DeleteTitle, Fmt.Lines(Fmt.Sentences(
                    device ? SftpMsg.DevicesHaveNoBinText(RecycleText.Kind) : SftpMsg.ServersHaveNoBinText(RecycleText.Kind),
                    SftpMsg.DeleteQuestionText(server, summary)),
                DialogText.Names(items.Select(i => i.Name))),
                DialogContractsMsg.DeletePermanently, danger: true))
            return;
        var job = Services.Jobs.Submit(new Core.Jobs.JobRequest { Kind = Core.Jobs.JobKind.Delete, Sources = items });
        Track(job, tab);
    }

    /// <summary>
    /// Open terminal on a server's folder (plan §14.1: an explicit SSH terminal): the OpenSSH client connects with its own
    /// known_hosts and lands in the folder. The host follows "--" so a name can never become an ssh option, and the
    /// folder is quoted for the server's shell.
    /// </summary>
    /// <summary>
    /// Why an administrator window (Windows), or FileCat running as root, opens no SSH terminal: the terminal and ssh run
    /// configuration from the profile, which under sudo -E is the caller's (I655).
    /// </summary>
    internal static LocalizedText SshTerminalRefusal(bool windows) => windows ? SftpMsg.TerminalNotElevatedText : SftpMsg.TerminalNotRootText;

    private void OpenSshTerminal(Location location)
    {
        if (Core.State.ProcessAuthority.IsElevatedOrRoot)
        {
            Notify(SshTerminalRefusal(OperatingSystem.IsWindows()), true);
            return;
        }
        if (location.Session is not { } id || Services.FindRemoteProfile(id) is not { } profile) return;
        if (profile.IsFtp)
        {
            Notify(SftpMsg.FtpHasNoTerminalText);
            return;
        }
        string? ssh = SystemSshClient.Find();
        if (ssh is null)
        {
            Notify(OperatingSystem.IsWindows() ? SftpMsg.SshNotFoundWindowsText("ssh") : SftpMsg.SshNotFoundText("ssh"), true);
            return;
        }
        var args = new List<string> { "-t" };
        if (profile.Port != 22) args.AddRange(["-p", profile.Port.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        if (profile.Auth == RemoteAuth.Key && profile.KeyFile is { Length: > 0 } key) args.AddRange(["-i", key]);
        args.AddRange(["-l", profile.User, "--", profile.Host]);
        string folder = Services.SftpProvider.Resolve(location);
        // l10n: technical (a command line for the server's shell)
        if (folder.StartsWith('/')) args.Add("cd " + Core.Tools.ShellQuoting.QuotePosix(folder) + " && exec \"${SHELL:-sh}\" -l");
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // A console program started from a window gets its own console window.
                var psi = new System.Diagnostics.ProcessStartInfo(ssh) { UseShellExecute = false, CreateNoWindow = false };
                foreach (var a in args) psi.ArgumentList.Add(a);
                System.Diagnostics.Process.Start(psi)?.Dispose();
            }
            else
            {
                string command = string.Join(' ', new[] { ssh }.Concat(args).Select(Core.Tools.ShellQuoting.QuotePosix));
                Services.Shell.RunInTerminal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), command, Services.Settings.Terminal.Shell);
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Notify(SftpMsg.TerminalNotStartedText(ErrorText.ForPeople(ex)), true);
        }
    }

    /// <summary>Closes the connections of the active tab's server; tabs keep their locations and reconnect on refresh.</summary>
    private void DisconnectSftp()
    {
        if (ActiveTab?.Location is not { Scheme: Core.Resources.Schemes.Sftp, Session: { } id } || Services.FindRemoteProfile(id) is not { } profile)
        {
            Notify(SftpMsg.NotAnSftpPanelText);
            return;
        }
        Services.Sftp.Disconnect(id);
        Notify(SftpMsg.DisconnectedText(profile.Display));
    }
}
