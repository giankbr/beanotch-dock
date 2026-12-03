using Microsoft.UI.Xaml.Media;

namespace BeanotchDock;

public enum ItemKind { App, Separator, Downloads, Trash, Start, Folder, Clock }

// One thing in the dock: the Start button, an app (kept, running, or both), the line before the stacks, Downloads or
// another folder kept as a stack, or the Recycle Bin.
public sealed class DockItem
{
    public ItemKind Kind { get; init; }
    // What groups an app's windows and its pin: its AppUserModelID, or its program path in lower case.
    public string Key { get; init; } = "";
    public string Label { get; set; } = "";
    public Pin? Pin { get; set; }
    // A folder kept in the dock, shown as a stack of its newest files.
    public string? Folder { get; init; }
    public ImageSource? Icon { get; set; }
    public List<nint> Windows { get; } = [];
    // The front window it was last seen with: where its program and ID come from when it isn't pinned.
    public Services.TaskWindow? Source { get; set; }
    public bool Active { get; set; }
    // A launch in progress: it bounces until a window shows up, or for a few seconds.
    public DateTimeOffset? LaunchedAt { get; set; }
    // Asking for attention (a window flashing on the taskbar): it bounces, as on the Mac, until you look.
    public DateTimeOffset? AttentionAt { get; set; }
    // Just minimized: the icon dips toward the bar for a moment, a cue that its window went down to the dock.
    public DateTimeOffset? MinimizedAt { get; set; }
    // One of the apps used lately, shown after the kept and open ones.
    public bool Recent { get; set; }
    // Where it sits along the dock, eased toward its target each frame.
    public double Scale { get; set; } = 1;
    public double X { get; set; }

    public bool Running => Windows.Count > 0;
    public bool IsApp => Kind == ItemKind.App;
}
