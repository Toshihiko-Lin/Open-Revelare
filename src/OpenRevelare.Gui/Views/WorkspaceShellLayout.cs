using Avalonia.Controls;
using OpenRevelare.Core;

namespace OpenRevelare.Gui.Views;

internal enum ContextToolKind { None, FilmCalibration, Crop, Dust }

internal readonly record struct WorkspaceLayoutKey(int Breakpoint, RenderWorkflowMode Workflow,
    ContextToolKind ContextTool, bool ContactsOpen, bool TimelineCollapsed, bool CompactFilmRail);

internal static class WorkspaceControlHost
{
    public static void Transfer(Control child, Decorator targetHost)
    {
        if (targetHost.Child == child) return;
        if (targetHost.Child != null) throw new InvalidOperationException("Workspace slot is occupied.");
        Detach(child);
        targetHost.Child = child;
    }

    public static void Transfer(Control child, Panel targetHost, int? index = null)
    {
        if (child.Parent == targetHost) return;
        Detach(child);
        targetHost.Children.Insert(index ?? targetHost.Children.Count, child);
    }

    private static void Detach(Control child)
    {
        switch (child.Parent)
        {
            case null: break;
            case Decorator host when host.Child == child: host.Child = null; break;
            case Panel panel: panel.Children.Remove(child); break;
            default: throw new InvalidOperationException("Unsupported workspace parent.");
        }
    }
}
