using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using FileCat.App.Services;
using FileCat.Core.Permissions;
using FileCat.App.Messages;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

internal sealed class PosixAccessEstimateView : StackPanel
{
    // Linux limits a process to 65536 supplementary groups.
    private const int GroupLimit = 65536;
    private const uint LastId = uint.MaxValue - 1;
    private readonly TextBox _user = new() { MaxLength = 10 };
    private readonly TextBox _group = new() { MaxLength = 10 };
    private readonly TextBox _supplementary = new() { MaxLength = GroupLimit * 12 };
    private readonly CheckBox _complete = new() { Content = PermissionsUiMsg.EveryGroupSupplied };
    private readonly TextBlock _problem = Line("");
    private readonly StackPanel _results = new() { Spacing = 4 };

    internal PosixAccessEstimateView(PermissionSnapshot snapshot, PosixAclEvaluation evaluator)
    {
        bool directory = snapshot.Binding?.Identity.Kind is PermissionObjectKind.Directory or PermissionObjectKind.VolumeRoot;
        (LocalizedText Right, byte Bits)[] checks = directory
            ? [(PermissionsUiMsg.ListNamesText, 4), (PermissionsUiMsg.WriteOnDirectoryText, 2), (PermissionsUiMsg.SearchKnownNamesText, 1),
                (PermissionsUiMsg.WriteAndSearchText, 3)]
            : [(PermissionsUiMsg.ReadContentText, 4), (PermissionsUiMsg.WriteContentText, 2), (PermissionsUiMsg.ExecutePermissionText, 1)];
        Spacing = 7;
        Children.Add(Line(Formatters.SafeName(snapshot.Subject.DisplayPath)));
        Children.Add(Line(PermissionsUiMsg.RulesObserved(snapshot.Access.ObservedAt.ToLocalTime().DateTime)));
        AddField(_user, PermissionsUiMsg.UserIdField);
        AddField(_group, PermissionsUiMsg.EffectiveGroupId);
        AddField(_supplementary, PermissionsUiMsg.SupplementaryGroupIds);
        Children.Add(_complete);
        AutomationProperties.SetLiveSetting(_problem, AutomationLiveSetting.Polite);
        Children.Add(_problem);
        AutomationProperties.SetName(_results, PermissionsUiMsg.Estimates);
        Children.Add(_results);
        Children.Add(Line(PermissionsUiMsg.ActualAccessUnknown));
        _complete.IsCheckedChanged += (_, _) => Refresh();
        Refresh();

        void AddField(TextBox field, string label)
        {
            AutomationProperties.SetName(field, label);
            Children.Add(new Label { Content = label, Target = field });
            Children.Add(field);
            field.PropertyChanged += (_, change) =>
            {
                if (change.Property == TextBox.TextProperty) Refresh();
            };
        }

        void Refresh()
        {
            _results.Children.Clear();
            _problem.IsVisible = true;
            if (!PosixAclEvaluation.TryParseId(_user.Text?.Trim(), out uint uid))
            {
                _problem.Text = PermissionsUiMsg.EnterUserId(LastId);
                return;
            }
            var groups = new HashSet<uint>();
            bool hasEffectiveGroup = !string.IsNullOrWhiteSpace(_group.Text);
            if (hasEffectiveGroup)
            {
                if (!PosixAclEvaluation.TryParseId(_group.Text?.Trim(), out uint gid))
                {
                    _problem.Text = PermissionsUiMsg.EnterGroupId(LastId);
                    return;
                }
                groups.Add(gid);
            }
            if (!string.IsNullOrWhiteSpace(_supplementary.Text))
            {
                string[] ids = _supplementary.Text.Split(',', StringSplitOptions.TrimEntries);
                if (ids.Length > GroupLimit)
                {
                    _problem.Text = PermissionsUiMsg.TooManyGroups(GroupLimit);
                    return;
                }
                foreach (string id in ids)
                {
                    if (!PosixAclEvaluation.TryParseId(id, out uint gid))
                    {
                        _problem.Text = PermissionsUiMsg.SeparateGroups;
                        return;
                    }
                    groups.Add(gid);
                }
            }
            _problem.IsVisible = false;
            foreach (var (right, bits) in checks)
            {
                var estimate = evaluator.Evaluate(bits, uid, groups, hasEffectiveGroup && _complete.IsChecked == true);
                var result = estimate.Granted switch
                {
                    true => PermissionsUiMsg.AclGrantsText,
                    false => PermissionsUiMsg.AclDeniesText,
                    null => PermissionsUiMsg.AclUnknownText
                };
                _results.Children.Add(Line(Fmt.Parts(right, result, PermissionsUiMsg.AccessClassRuleText(estimate.AccessClass))));
            }
        }
    }

    private static TextBlock Line(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
}
