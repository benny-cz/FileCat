using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.App.ViewModels;

/// <summary>Arranging panels from the keyboard (plan §4.1, ADR-18): every drag has a command.</summary>
public sealed partial class MainViewModel
{
    /// <summary>Whether a layout command applies now, or null for other commands.</summary>
    private CommandAvailability? LayoutAvailability(string id)
    {
        int panels = Workspace.Panels.Count;
        return id switch
        {
            CommandIds.PanelMoveLeft or CommandIds.PanelMoveRight or CommandIds.PanelMoveUp or CommandIds.PanelMoveDown
                or CommandIds.RotatePanels or CommandIds.EqualizePanels or CommandIds.ResizePanel when panels < 2 =>
                CommandAvailability.No(LayoutMsg.OnePanelAddAnotherText),
            CommandIds.ResizePanel when Workspace.MaximizedPanel is not null =>
                CommandAvailability.No(LayoutMsg.RestoreBeforeResizingText()),
            CommandIds.ResizePanel when _view is not IWorkspaceViewportProvider { WorkspaceViewport: { } } =>
                CommandAvailability.No(LayoutMsg.StillMeasuringResizeText),
            CommandIds.ResizePanel when _view is IWorkspaceViewportProvider { WorkspaceViewport: { } room }
                && !PanelLayout.Fits(Workspace.LayoutTree, room.Width, room.Height) =>
                CommandAvailability.No(LayoutMsg.CrampedText),
            CommandIds.PanelSwapPlaces when Workspace.ActiveTarget is null =>
                CommandAvailability.No(panels < 2 ? LayoutMsg.OnlyOnePanelText : LayoutMsg.NoTargetText()),
            CommandIds.AddPanel => PanelAdditionAvailability(Workspace.ActivePanel, DockSide.Right),
            CommandIds.AddPanelBelow => PanelAdditionAvailability(Workspace.ActivePanel, DockSide.Bottom),
            _ => null,
        };
    }

    /// <summary>Runs a layout command; false for other commands.</summary>
    private bool ExecuteLayoutCommand(string id)
    {
        if (Workspace.ActivePanel is not { } panel) return false;
        switch (id)
        {
            case CommandIds.PanelMoveLeft: Move(DockSide.Left); return true;
            case CommandIds.PanelMoveRight: Move(DockSide.Right); return true;
            case CommandIds.PanelMoveUp: Move(DockSide.Top); return true;
            case CommandIds.PanelMoveDown: Move(DockSide.Bottom); return true;
            case CommandIds.PanelSwapPlaces:
                if (Workspace.ActiveTarget is { } target)
                {
                    Workspace.SwapPanelPlaces(panel, target);
                    Notify(LayoutMsg.TradedPlacesText(panel.Number, target.Number));
                }
                View.FocusActivePanel();
                return true;
            case CommandIds.RotatePanels:
                Workspace.RotateSplit(panel);
                View.FocusActivePanel();
                return true;
            case CommandIds.EqualizePanels:
                Workspace.EqualizeSizes();
                View.FocusActivePanel();
                return true;
            case CommandIds.ResizePanel:
                if (_view is not IPanelResizeActions resize || !resize.BeginPanelResize(panel))
                    Notify(LayoutMsg.NoBoundaryText);
                return true;
            case CommandIds.AddPanelBelow:
                if (!RoomForPanel(panel, DockSide.Bottom)) return true;
                Workspace.Activate(Workspace.AddPanel(side: DockSide.Bottom));
                View.FocusActivePanel();
                return true;
        }
        return false;

        void Move(DockSide side)
        {
            if (!Workspace.MovePanelToward(panel, side)) Notify(LayoutMsg.AtEdgeText(panel.Number, side));
            else Notify(Beside(panel) is { } neighbors ? LayoutMsg.MovedBesideText(panel.Number, neighbors, side) : LayoutMsg.MovedText(panel.Number, side));
            View.FocusActivePanel();
        }
    }

    /// <summary>Where a panel is now, by up to two neighbors ("right of panel 2, above panel 3"); null without a neighbor.</summary>
    private LocalizedText? Beside(PanelViewModel panel)
    {
        var parts = new List<LocalizedText>();
        foreach (var side in new[] { DockSide.Left, DockSide.Top, DockSide.Right, DockSide.Bottom })
        {
            // The neighbor on its left has the panel on the right: "right of panel 2".
            if (PanelLayout.Neighbor(Workspace.LayoutTree, panel.Id, side) is { } id && Workspace.Panels.FirstOrDefault(p => p.Id == id) is { } other)
                parts.Add(LayoutMsg.BesideText(other.Number, side));
            if (parts.Count == 2) break;
        }
        return parts.Count == 0 ? null : Fmt.List(parts, ListKind.Plain);
    }

    /// <summary>
    /// Whether a new panel beside <paramref name="panel"/> leaves every panel its minimum size in this window; says why
    /// not when it does not.
    /// </summary>
    private bool RoomForPanel(PanelViewModel panel, DockSide side)
    {
        var availability = PanelAdditionAvailability(panel, side);
        if (availability.Enabled) return true;
        Notify(availability.Reason!);
        return false;
    }

    private CommandAvailability PanelAdditionAvailability(PanelViewModel? panel, DockSide side)
    {
        if (panel is null) return CommandAvailability.No(LayoutMsg.ChoosePanelText);
        if (Workspace.Panels.Count >= WorkspaceViewModel.MaxPanels)
            return CommandAvailability.No(LayoutMsg.AtMostPanelsText(WorkspaceViewModel.MaxPanels));
        if (_view is not IWorkspaceViewportProvider { WorkspaceViewport: { } room })
            return CommandAvailability.No(LayoutMsg.StillMeasuringAddText);
        var tree = PanelLayout.Insert(Workspace.LayoutTree, "new panel", panel.Id, side);
        return PanelLayout.Fits(tree, room.Width, room.Height)
            ? CommandAvailability.Yes
            : CommandAvailability.No(LayoutMsg.NoRoomText((long)PanelLayout.PanelMinWidth, (long)PanelLayout.PanelMinHeight));
    }
}
