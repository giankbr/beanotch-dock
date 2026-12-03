using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace BeanotchDock.Services;

// One entry in an app's jump list: what the app would show when you right-click its taskbar button. The label is how
// Windows names it (a file's title, or its full path), the path is the document to open.
public sealed record JumpEntry(string Label, string Path);

// An app's jump list, the Recent and Frequent documents Windows keeps for it. Read through the shell's own
// IApplicationDocumentLists — the supported way an app reads back its own lists — so there's no undocumented binary to
// parse. Keyed by the app's AppUserModelID; an app with no ID, or no history yet, simply has nothing to show.
static partial class JumpList
{
    // ADLT_RECENT = 0, ADLT_FREQUENT = 1.
    public static List<JumpEntry> Recent(string aumid, int max) => Read(aumid, 0, max);
    public static List<JumpEntry> Frequent(string aumid, int max) => Read(aumid, 1, max);

    private static readonly Guid ApplicationDocumentLists = new("86bec222-30f2-47e0-9f25-60d11cd75c28");
    private static readonly Guid IID_IObjectArray = new("92ca9dcd-5622-4bba-a805-5e9f541bd8c9");
    private static readonly Guid IID_IShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

    // SIGDN: how to name a shell item.
    private const uint NORMALDISPLAY = 0x00000000; // its title, as the jump list shows it
    private const uint FILESYSPATH = 0x80058000;   // its full path on disk, what we open

    private static List<JumpEntry> Read(string aumid, uint listType, int max)
    {
        var entries = new List<JumpEntry>();
        if (string.IsNullOrEmpty(aumid)) return entries;
        if (CoCreateInstance(ApplicationDocumentLists, 0, 1, typeof(IApplicationDocumentLists).GUID, out var listsPtr) != 0 || listsPtr == 0)
            return entries;
        try
        {
            var lists = (IApplicationDocumentLists)Wrappers.GetOrCreateObjectForComInstance(listsPtr, CreateObjectFlags.UniqueInstance);
            lists.SetAppID(aumid);
            nint arrayPtr;
            try { arrayPtr = lists.GetList(listType, (uint)max, IID_IObjectArray); }
            catch (COMException) { return entries; }
            if (arrayPtr == 0) return entries;
            try
            {
                var array = (IObjectArray)Wrappers.GetOrCreateObjectForComInstance(arrayPtr, CreateObjectFlags.UniqueInstance);
                var count = Math.Min(array.GetCount(), (uint)max);
                for (uint i = 0; i < count; i++)
                {
                    nint itemPtr;
                    // An entry that isn't a file (a task verb, a custom link) isn't an IShellItem; skip it.
                    try { itemPtr = array.GetAt(i, IID_IShellItem); }
                    catch (COMException) { continue; }
                    if (itemPtr == 0) continue;
                    try
                    {
                        var item = (IShellItem)Wrappers.GetOrCreateObjectForComInstance(itemPtr, CreateObjectFlags.UniqueInstance);
                        string path;
                        try { path = item.GetDisplayName(FILESYSPATH); }
                        catch (COMException) { continue; } // not a filesystem item
                        if (string.IsNullOrEmpty(path)) continue;
                        string label;
                        try { label = item.GetDisplayName(NORMALDISPLAY); }
                        catch (COMException) { label = System.IO.Path.GetFileName(path); }
                        entries.Add(new JumpEntry(string.IsNullOrEmpty(label) ? System.IO.Path.GetFileName(path) : label, path));
                    }
                    finally { Marshal.Release(itemPtr); }
                }
            }
            finally { Marshal.Release(arrayPtr); }
        }
        catch (COMException) { }
        finally { Marshal.Release(listsPtr); }
        return entries;
    }

    private static readonly StrategyBasedComWrappers Wrappers = new();

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint instance);

    // Feeds a file into the current process's own jump list and the system's Recent list, the way an app records a
    // document it just opened. Used only to prove the read path round-trips on a fresh machine.
    [LibraryImport("shell32.dll", EntryPoint = "SHAddToRecentDocs", StringMarshalling = StringMarshalling.Utf16)]
    private static partial void AddToRecentDocs(uint flags, string path); // SHARD_PATHW = 3

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SetCurrentProcessExplicitAppUserModelID(string appID);

    // CI only: a fresh runner has no jump list history, so seed the process's own list with real files and read it back,
    // proving the IApplicationDocumentLists path works end to end on real Windows. Reports each COM step's HRESULT and
    // raw counts, so an empty result tells apart "no data" from "call failed" — and probes a few system apps that may
    // already have history. The shell writes the list asynchronously, so give it a moment.
    public static string Diagnose(IReadOnlyCollection<string> seedFiles, IReadOnlyCollection<string> probeAumids)
    {
        var log = new System.Text.StringBuilder();
        const string id = "Beanotch.Dock.SnapTest";
        var set = SetCurrentProcessExplicitAppUserModelID(id);
        log.AppendLine($"SetCurrentProcessExplicitAppUserModelID({id}) -> 0x{set:X8}");
        foreach (var file in seedFiles) { AddToRecentDocs(3, file); log.AppendLine($"SHAddToRecentDocs: {file}"); }
        System.Threading.Thread.Sleep(2000);

        foreach (var aumid in new[] { id }.Concat(probeAumids))
        {
            log.AppendLine();
            log.AppendLine($"# {aumid}");
            foreach (var (name, type) in new[] { ("recent", 0u), ("frequent", 1u) })
            {
                var co = CoCreateInstance(ApplicationDocumentLists, 0, 1, typeof(IApplicationDocumentLists).GUID, out var p);
                if (co != 0 || p == 0) { log.AppendLine($"  {name}: CoCreateInstance -> 0x{co:X8}"); continue; }
                try
                {
                    var lists = (IApplicationDocumentLists)Wrappers.GetOrCreateObjectForComInstance(p, CreateObjectFlags.UniqueInstance);
                    lists.SetAppID(aumid);
                    nint arr;
                    try { arr = lists.GetList(type, 20, IID_IObjectArray); }
                    catch (COMException e) { log.AppendLine($"  {name}: GetList threw 0x{e.HResult:X8}"); continue; }
                    if (arr == 0) { log.AppendLine($"  {name}: GetList -> null"); continue; }
                    try
                    {
                        var array = (IObjectArray)Wrappers.GetOrCreateObjectForComInstance(arr, CreateObjectFlags.UniqueInstance);
                        var count = array.GetCount();
                        log.AppendLine($"  {name}: GetCount = {count}");
                        for (uint i = 0; i < count; i++)
                        {
                            try
                            {
                                var ip = array.GetAt(i, IID_IShellItem);
                                try
                                {
                                    var item = (IShellItem)Wrappers.GetOrCreateObjectForComInstance(ip, CreateObjectFlags.UniqueInstance);
                                    log.AppendLine($"    [{i}] {item.GetDisplayName(NORMALDISPLAY)} | {item.GetDisplayName(FILESYSPATH)}");
                                }
                                finally { Marshal.Release(ip); }
                            }
                            catch (COMException e) { log.AppendLine($"    [{i}] not an IShellItem (0x{e.HResult:X8})"); }
                        }
                    }
                    finally { Marshal.Release(arr); }
                }
                catch (COMException e) { log.AppendLine($"  {name}: threw 0x{e.HResult:X8}"); }
                finally { Marshal.Release(p); }
            }
        }
        return log.ToString();
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("3c594f9f-9f30-47a1-979a-c9e83d3d0a06")]
    internal partial interface IApplicationDocumentLists
    {
        void SetAppID(string appID);
        nint GetList(uint listType, uint itemsDesired, in Guid riid);
    }

    [GeneratedComInterface]
    [Guid("92ca9dcd-5622-4bba-a805-5e9f541bd8c9")]
    internal partial interface IObjectArray
    {
        uint GetCount();
        nint GetAt(uint index, in Guid riid);
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    internal partial interface IShellItem
    {
        nint BindToHandler(nint bindContext, in Guid bhid, in Guid riid);
        nint GetParent();
        string GetDisplayName(uint sigdn);
        uint GetAttributes(uint mask);
        int Compare(nint other, uint hint);
    }
}
