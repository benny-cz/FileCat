using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using FileCat.Core.Analysis;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private sealed partial class IndexedSessionView
    {
        private readonly TextBox _indexedTypedPath = new() { IsVisible = false };
        private AnalysisTypedPathLookup? _typedPathLookup;
        private CancellationTokenSource? _typedPathCancel;

        private Control IndexedTypedPathControl(Control trail)
        {
            AutomationProperties.SetName(_indexedTypedPath, "Captured path");
            AutomationProperties.SetHelpText(_indexedTypedPath, "Enter goes to this captured folder or file. Escape returns to the breadcrumbs.");
            var go = ActionButton("Go to…", () =>
            {
                if (_grouping is not null)
                {
                    _status.Text = "Choose the captured folders view to type a path.";
                    return;
                }
                _indexedTypedPath.Text = CurrentIndexedPath();
                trail.IsVisible = false;
                _indexedTypedPath.IsVisible = true;
                _indexedTypedPath.Focus();
                _indexedTypedPath.SelectAll();
            }, "Type a path within the captured locations.");
            void CloseEntry(bool focusTrail)
            {
                _indexedTypedPath.IsVisible = false;
                trail.IsVisible = true;
                if (focusTrail) go.Focus(NavigationMethod.Tab);
            }
            _indexedTypedPath.AddHandler(KeyDownEvent, async (_, args) =>
            {
                if (args.KeyModifiers != KeyModifiers.None) return;
                if (args.Key == Key.Escape)
                {
                    args.Handled = true;
                    CancelIndexedPathRequest();
                    CloseEntry(focusTrail: true);
                }
                if (args.Key != Key.Enter) return;
                args.Handled = true;
                if (await GoToIndexedPathAsync(_indexedTypedPath.Text ?? "")) CloseEntry(focusTrail: false);
            }, RoutingStrategies.Tunnel);
            return new StackPanel { Spacing = 4, Children = { new Grid { Children = { trail, _indexedTypedPath } }, go } };
        }

        private string CurrentIndexedPath()
        {
            var page = _shownPage;
            if (page?.Scope is not { } scope || !page.AncestorsComplete) return "";
            var root = _source.Descriptor.Roots.FirstOrDefault(root => root.Id == scope.Path.RootId);
            if (root is null) return "";
            var parts = page.Ancestors.Skip(1).Select(part => part.Name).ToList();
            if (scope.Path.ParentId != 0) parts.Add(scope.Path.Name);
            if (parts.Count == 0) return root.DisplayLocator;
            char separator = root.NameRules == AnalysisNameRules.Windows ? '\\' : '/';
            return root.DisplayLocator.TrimEnd(separator) + separator + string.Join(separator, parts);
        }

        private async Task<bool> GoToIndexedPathAsync(string text)
        {
            if (_disposed || _building || _grouping is not null) return false;
            CancelIndexedPathRequest();
            using var work = _actualWork.Enter();
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_selectionLifetime.Token);
            _typedPathCancel = cancel;
            var explorer = _explorer;
            ulong scope = _scope;
            int navigation = _navigation;
            var sort = (AnalysisHierarchySort)_sort.SelectedIndex;
            bool descending = _descending.IsChecked == true;
            bool Current() => !_disposed && !_building && !cancel.IsCancellationRequested && ReferenceEquals(_typedPathCancel, cancel) &&
                ReferenceEquals(_explorer, explorer) && navigation == _navigation && sort == (AnalysisHierarchySort)_sort.SelectedIndex &&
                descending == (_descending.IsChecked == true);
            _status.Text = "Looking up the path in the captured locations…";
            try
            {
                if (_typedPathLookup is null)
                {
                    var built = await _source.OpenTypedPathLookupAsync(cancel.Token);
                    if (!Current()) { await built.DisposeAsync(); return false; }
                    _typedPathLookup = built;
                }
                var match = await _typedPathLookup.ResolveAsync(text, scope, cancel.Token);
                if (!Current()) return false;
                if (match.Path is not { } path) { _status.Text = match.Problem; return false; }
                ulong offset = 0;
                try
                {
                    if (path.Kind != AnalysisKind.Directory || explorer.Filter is not null)
                    {
                        if (explorer.GeometrySkipped == 0)
                            offset = (await explorer.LocateChildAsync(path.Id, sort, descending, cancel.Token)).Offset;
                        else
                        {
                            await using var folderView = await explorer.CreateScopeAsync(path.ParentId, 0, cancel.Token);
                            offset = (await folderView.LocateChildAsync(path.Id, sort, descending, cancel.Token)).Offset;
                        }
                    }
                }
                catch (InvalidOperationException) when (explorer.Filter is not null)
                {
                    if (Current()) _status.Text = "This captured path is hidden by the current filter. Clear the filter to go there.";
                    return false;
                }
                if (!Current()) return false;
                ulong folder = path.Kind == AnalysisKind.Directory ? path.Id : path.ParentId;
                bool shown = await NavigateAsync(folder, path.Id == folder ? 0 : offset, cancellation: cancel.Token,
                    geometrySkipped: 0, typedPath: true);
                if (!shown || cancel.IsCancellationRequested) return false;
                int displayedNavigation = _navigation;
                if (path.Id != folder) await RestoreRuntimeFocusAsync(path.Id);
                if (_disposed || cancel.IsCancellationRequested || displayedNavigation != _navigation) return false;
                Controls.ListKeys.Focus(_list);
                return true;
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return false; }
            catch (Exception error) when (Expected(error))
            {
                RememberViewCloseFailure(error);
                if (Current()) _status.Text = "Captured path lookup is unavailable. " + AnalysisNames.Display(error.Message, 400);
                return false;
            }
            finally { if (ReferenceEquals(_typedPathCancel, cancel)) _typedPathCancel = null; }
        }

        private void CancelIndexedPathRequest() => _typedPathCancel?.Cancel();

        private async Task CloseIndexedPathLookupAsync()
        {
            CancelIndexedPathRequest();
            if (_typedPathLookup is { } lookup) await lookup.DisposeAsync();
        }
    }
}
