using System.Drawing;
using System.Runtime.InteropServices;

namespace Touchdown;

// Native Windows UI Automation (COM). This file intentionally does not use the managed UIA wrapper
// because loading the managed library registers legacy MSAA proxy translators process-wide and slows
// down reads on apps like LibreOffice by orders of magnitude. Only the vtable slots Touchdown calls are declared.

[ComImport, Guid("e22ad333-b25f-460c-83d0-0581107395c9")]
internal class CUIAutomation8;

[ComImport, Guid("34723aff-0c9d-49d0-9896-7ab52df8cd8a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomation2
{
    void _VtblGap0_3();
    IUIAutomationElement ElementFromHandle(IntPtr window);
    void _VtblGap1_3();
    IUIAutomationElement? ElementFromHandleBuildCache(IntPtr window, IUIAutomationCacheRequest request);
    IUIAutomationElement? ElementFromPointBuildCache(Native.Point at, IUIAutomationCacheRequest request);
    IUIAutomationElement? GetFocusedElementBuildCache(IUIAutomationCacheRequest request);
    void _VtblGap2_1();
    IUIAutomationTreeWalker ControlViewWalker { get; }
    void _VtblGap3_2();
    IUIAutomationCondition RawViewCondition { get; }
    IUIAutomationCondition ControlViewCondition { get; }
    void _VtblGap4_1();
    IUIAutomationCacheRequest CreateCacheRequest();
    void _VtblGap5_2();
    IUIAutomationCondition CreatePropertyCondition(int property, object value);
    void _VtblGap6_1();
    IUIAutomationCondition CreateAndCondition(IUIAutomationCondition one, IUIAutomationCondition other);
    void _VtblGap7_2();
    IUIAutomationCondition CreateOrCondition(IUIAutomationCondition one, IUIAutomationCondition other);
    void _VtblGap8_29();
    int AutoSetFocus { get; set; }
    uint ConnectionTimeout { get; set; }
    uint TransactionTimeout { get; set; }
}

[ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationCondition;

[ComImport, Guid("b32a92b5-bc25-4078-9c08-d7ee95c48e03"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationCacheRequest
{
    void AddProperty(int property);
    void AddPattern(int pattern);
    void _VtblGap0_1();
    int TreeScope { get; set; }
    IUIAutomationCondition TreeFilter { get; set; }
}

[ComImport, Guid("4042c624-389c-4afc-a630-9df854a541fc"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationTreeWalker
{
    void _VtblGap0_6();
    IUIAutomationElement? GetParentElementBuildCache(IUIAutomationElement element, IUIAutomationCacheRequest request);
}

[ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationElementArray
{
    int Length { get; }
    IUIAutomationElement GetElement(int index);
}

[ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationElement
{
    void SetFocus();
    void _VtblGap0_3();
    IUIAutomationElement? FindFirstBuildCache(int scope, IUIAutomationCondition condition, IUIAutomationCacheRequest request);
    IUIAutomationElementArray? FindAllBuildCache(int scope, IUIAutomationCondition condition, IUIAutomationCacheRequest request);
    IUIAutomationElement BuildUpdatedCache(IUIAutomationCacheRequest request);
    [return: MarshalAs(UnmanagedType.Struct)]
    object? GetCurrentPropertyValue(int property);
    void _VtblGap1_2();
    [return: MarshalAs(UnmanagedType.Struct)]
    object? GetCachedPropertyValueEx(int property, int ignoreDefault);
    void _VtblGap2_2();
    [return: MarshalAs(UnmanagedType.IUnknown)]
    object? GetCurrentPattern(int pattern);
    void _VtblGap3_2();
    IUIAutomationElementArray? GetCachedChildren();
    void _VtblGap4_32();
    int CachedProcessId { get; }
    int CachedControlType { get; }
    string? CachedLocalizedControlType { get; }
    string? CachedName { get; }
    void _VtblGap5_2();
    int CachedHasKeyboardFocus { get; }
    int CachedIsKeyboardFocusable { get; }
    int CachedIsEnabled { get; }
    string? CachedAutomationId { get; }
    string? CachedClassName { get; }
    string? CachedHelpText { get; }
    void _VtblGap6_3();
    int CachedIsPassword { get; }
    IntPtr CachedNativeWindowHandle { get; }
    void _VtblGap7_1();
    int CachedIsOffscreen { get; }
    void _VtblGap8_1();
    string? CachedFrameworkId { get; }
    void _VtblGap9_2();
    Native.Rect CachedBoundingRectangle { get; }
}

[ComImport, Guid("a94cd8b1-0844-4cd6-9d2d-640537ab39e9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationValuePattern
{
    void SetValue([MarshalAs(UnmanagedType.BStr)] string value);
    string? CurrentValue { [return: MarshalAs(UnmanagedType.BStr)] get; }
}

/// <summary>Fast native COM UI Automation reader matching ElementReader's contract without loading the managed wrapper.</summary>
internal static class NativeUiaReader
{
    private const int MaxElements = 120;
    private const int TreeScopeDescendants = 4;

    private const int ValuePatternId = 10002;
    private const int BoundingRectanglePropertyId = 30001;
    private const int ControlTypePropertyId = 30003;
    private const int NamePropertyId = 30005;
    private const int IsPasswordPropertyId = 30019;
    private const int IsOffscreenPropertyId = 30022;

    private const uint ConnectionTimeoutMs = 900;
    private const uint TransactionTimeoutMs = 900;

    private static readonly (int Id, string Kind)[] InteractiveTypes =
    [
        (50000, "Button"),
        (50004, "Edit"),
        (50005, "Hyperlink"),
        (50002, "CheckBox"),
        (50003, "ComboBox"),
        (50007, "ListItem"),
        (50011, "MenuItem"),
        (50013, "RadioButton"),
        (50019, "TabItem"),
        (50024, "TreeItem")
    ];

    private static readonly Dictionary<int, string> KindById = InteractiveTypes.ToDictionary(t => t.Id, t => t.Kind);

    private sealed record Session(
        IUIAutomation2 Client,
        IUIAutomationCacheRequest ElementsRequest,
        IUIAutomationCondition VisibleInteractiveCondition,
        IUIAutomationCacheRequest NameRequest,
        IUIAutomationCacheRequest FocusRequest,
        IUIAutomationCacheRequest PasswordRequest,
        IUIAutomationCondition PasswordCondition);

    // Initialize on a thread-pool thread so calls from an STA UI thread never deadlock on message pumping.
    private static readonly Lazy<Session> Open = new(() => Task.Run(Connect).GetAwaiter().GetResult());

    private static Session Connect()
    {
        var client = (IUIAutomation2)new CUIAutomation8();
        client.ConnectionTimeout = ConnectionTimeoutMs;
        client.TransactionTimeout = TransactionTimeoutMs;
        client.AutoSetFocus = 0;

        var notOffscreen = client.CreatePropertyCondition(IsOffscreenPropertyId, false);
        var kindCondition = client.CreatePropertyCondition(ControlTypePropertyId, InteractiveTypes[0].Id);
        for (int i = 1; i < InteractiveTypes.Length; i++)
        {
            var next = client.CreatePropertyCondition(ControlTypePropertyId, InteractiveTypes[i].Id);
            var combined = client.CreateOrCondition(kindCondition, next);
            Release(kindCondition);
            Release(next);
            kindCondition = combined;
        }
        var visibleInteractive = client.CreateAndCondition(kindCondition, notOffscreen);
        Release(kindCondition);

        var elementsRequest = client.CreateCacheRequest();
        elementsRequest.AddProperty(NamePropertyId);
        elementsRequest.AddProperty(ControlTypePropertyId);
        elementsRequest.AddProperty(BoundingRectanglePropertyId);

        var nameRequest = client.CreateCacheRequest();
        nameRequest.AddProperty(NamePropertyId);

        var focusRequest = client.CreateCacheRequest();
        focusRequest.AddProperty(NamePropertyId);
        focusRequest.AddProperty(IsPasswordPropertyId);

        var isPassword = client.CreatePropertyCondition(IsPasswordPropertyId, true);
        var passwordCondition = client.CreateAndCondition(isPassword, notOffscreen);
        Release(isPassword);
        Release(notOffscreen);

        var passwordRequest = client.CreateCacheRequest();
        passwordRequest.AddProperty(BoundingRectanglePropertyId);
        passwordRequest.AddProperty(IsOffscreenPropertyId);

        return new Session(client, elementsRequest, visibleInteractive, nameRequest, focusRequest, passwordRequest, passwordCondition);
    }

    public static List<ScreenElement> Read(IntPtr window, int width, int height, double scale, int screenX, int screenY)
    {
        var list = new List<ScreenElement>();
        if (window == IntPtr.Zero || width <= 0 || height <= 0) return list;

        IUIAutomationElement? root = null;
        IUIAutomationElementArray? found = null;
        try
        {
            var session = Open.Value;
            root = session.Client.ElementFromHandleBuildCache(window, session.NameRequest);
            if (root is null) return list;

            found = root.FindAllBuildCache(TreeScopeDescendants, session.VisibleInteractiveCondition, session.ElementsRequest);
            if (found is null) return list;

            int count = found.Length;
            for (int i = 0; i < count && list.Count < MaxElements; i++)
            {
                IUIAutomationElement? element = null;
                try
                {
                    element = found.GetElement(i);
                    var box = element.CachedBoundingRectangle;
                    int boxW = box.Right - box.Left;
                    int boxH = box.Bottom - box.Top;
                    var name = (element.CachedName ?? "").Replace('\n', ' ').Trim();
                    if (boxW < 4 || boxH < 4 || name.Length == 0) continue;

                    int x = (int)((box.Left + boxW / 2.0 - screenX) * scale);
                    int y = (int)((box.Top + boxH / 2.0 - screenY) * scale);
                    if (x < 0 || y < 0 || x >= width || y >= height) continue;

                    if (!KindById.TryGetValue(element.CachedControlType, out var kind)) continue;
                    list.Add(new ScreenElement(list.Count + 1, kind, name.Length > 80 ? name[..80] : name, x, y));
                }
                catch (COMException)
                {
                    // Skip elements that disappeared or timed out mid-enumeration.
                }
                finally
                {
                    Release(element);
                }
            }
        }
        catch (COMException)
        {
            // Element unavailable or provider timed out.
        }
        finally
        {
            Release(found);
            Release(root);
        }
        return list;
    }

    public static string NameAt(int x, int y)
    {
        IUIAutomationElement? element = null;
        try
        {
            var session = Open.Value;
            element = session.Client.ElementFromPointBuildCache(new Native.Point { X = x, Y = y }, session.NameRequest);
            return element?.CachedName ?? "";
        }
        catch (COMException)
        {
            return "";
        }
        finally
        {
            Release(element);
        }
    }

    public static (string Name, bool Password) Focused()
    {
        IUIAutomationElement? element = null;
        try
        {
            var session = Open.Value;
            element = session.Client.GetFocusedElementBuildCache(session.FocusRequest);
            return element is null ? ("", false) : (element.CachedName ?? "", element.CachedIsPassword != 0);
        }
        catch (COMException)
        {
            return ("", false);
        }
        finally
        {
            Release(element);
        }
    }

    public static string? FocusedValue()
    {
        IUIAutomationElement? element = null;
        object? rawPattern = null;
        try
        {
            var session = Open.Value;
            element = session.Client.GetFocusedElementBuildCache(session.FocusRequest);
            if (element is null) return null;
            rawPattern = element.GetCurrentPattern(ValuePatternId);
            return rawPattern is IUIAutomationValuePattern valuePattern ? valuePattern.CurrentValue ?? "" : null;
        }
        catch (COMException)
        {
            return null;
        }
        finally
        {
            Release(rawPattern);
            Release(element);
        }
    }

    public static List<Rectangle> PasswordRects(IntPtr window)
    {
        var rects = new List<Rectangle>();
        if (window == IntPtr.Zero) return rects;

        IUIAutomationElement? root = null;
        IUIAutomationElementArray? found = null;
        try
        {
            var session = Open.Value;
            root = session.Client.ElementFromHandleBuildCache(window, session.NameRequest);
            if (root is null) return rects;

            found = root.FindAllBuildCache(TreeScopeDescendants, session.PasswordCondition, session.PasswordRequest);
            if (found is null) return rects;

            int count = found.Length;
            for (int i = 0; i < count; i++)
            {
                IUIAutomationElement? element = null;
                try
                {
                    element = found.GetElement(i);
                    if (element.CachedIsOffscreen != 0) continue;
                    var box = element.CachedBoundingRectangle;
                    int w = box.Right - box.Left;
                    int h = box.Bottom - box.Top;
                    if (w <= 0 || h <= 0) continue;
                    rects.Add(new Rectangle(box.Left, box.Top, w, h));
                }
                catch (COMException)
                {
                    // Skip gone elements.
                }
                finally
                {
                    Release(element);
                }
            }
        }
        catch (COMException)
        {
            // Element unavailable or provider timed out.
        }
        finally
        {
            Release(found);
            Release(root);
        }
        return rects;
    }

    private static void Release(object? comObject)
    {
        if (comObject is not null && Marshal.IsComObject(comObject))
        {
            try
            {
                Marshal.FinalReleaseComObject(comObject);
            }
            catch (ArgumentException)
            {
                // Already released.
            }
        }
    }
}
