using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace MarkText.Revive.Editor;

/// <summary>
/// Input methods, through IMM32. WPF shows a composition in a window of its own unless the control is one of its text
/// boxes, so the messages are handled here: the text being composed is laid out inline, the candidate list follows it.
/// </summary>
internal sealed partial class EditorView
{
    private const int WM_INPUTLANGCHANGE = 0x51, WM_IME_STARTCOMPOSITION = 0x10D, WM_IME_ENDCOMPOSITION = 0x10E, WM_IME_COMPOSITION = 0x10F,
        WM_IME_SETCONTEXT = 0x281, WM_IME_REQUEST = 0x288, WM_MOUSEHWHEEL = 0x20E;
    private const int GCS_COMPSTR = 8, GCS_COMPATTR = 0x10, GCS_COMPCLAUSE = 0x20, GCS_CURSORPOS = 0x80, GCS_RESULTSTR = 0x800;
    private const int IMR_QUERYCHARPOSITION = 6;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CompositionForm { public int Style; public NativePoint Position; public NativeRect Area; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CandidateForm { public int Index, Style; public NativePoint Position; public NativeRect Area; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CharPosition { public int Size, Character; public NativePoint Position; public int LineHeight; public NativeRect Document; }

    [DllImport("imm32.dll")] private static extern IntPtr ImmGetContext(IntPtr window);
    [DllImport("imm32.dll")] private static extern bool ImmReleaseContext(IntPtr window, IntPtr context);
    [DllImport("imm32.dll")] private static extern bool ImmAssociateContextEx(IntPtr window, IntPtr context, int flags);
    [DllImport("imm32.dll")] private static extern bool ImmNotifyIME(IntPtr context, int action, int index, int value);
    [DllImport("imm32.dll")] private static extern bool ImmSetCompositionWindow(IntPtr context, ref CompositionForm form);
    [DllImport("imm32.dll")] private static extern bool ImmSetCandidateWindow(IntPtr context, ref CandidateForm form);
    [DllImport("imm32.dll", CharSet = CharSet.Unicode)] private static extern int ImmGetCompositionStringW(IntPtr context, int index, byte[]? buffer, int length);
    [DllImport("msctf.dll")] private static extern int TF_CreateThreadMgr(out ITfThreadMgr manager);

    [ComImport, Guid("aa80e801-2021-11d2-93e0-0060b067b86e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITfThreadMgr
    {
        void Activate(out int client);
        void Deactivate();
        void CreateDocumentMgr(out IntPtr manager);
        void EnumDocumentMgrs(out IntPtr managers);
        void GetFocus(out IntPtr manager);
        void SetFocus(IntPtr manager);
    }

    private Composition? _composition;
    private HwndSource? _source;
    private static ITfThreadMgr? s_threadManager;

    private void InitializeInputMethod()
    {
        // WPF must neither create its own text store nor translate the messages handled below.
        InputMethod.SetIsInputMethodSuspended(this, true);
        PresentationSource.AddSourceChangedHandler(this, (_, e) =>
        {
            _source?.RemoveHook(OnMessage);
            _source = e.NewSource as HwndSource;
            _source?.AddHook(OnMessage);
        });
    }

    public bool IsComposing => _composition is not null;

    private void FocusInputMethod()
    {
        if (_source is null || Session.IsReadOnly) return;
        const int IACE_DEFAULT = 0x10;
        ImmAssociateContextEx(_source.Handle, IntPtr.Zero, IACE_DEFAULT);
        try
        {
            // Without this the text services keep talking to the document that WPF created and ignore the IMM context.
            if (s_threadManager is null) TF_CreateThreadMgr(out s_threadManager);
            s_threadManager?.SetFocus(IntPtr.Zero);
        }
        catch (Exception e) when (e is COMException or DllNotFoundException or EntryPointNotFoundException or InvalidCastException) { }
    }

    private IntPtr OnMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WM_MOUSEHWHEEL && IsMouseOver)
        {
            handled = ScrollSideways(Mouse.GetPosition(this), (short)((long)wParam >> 16));
            return IntPtr.Zero;
        }
        if (!IsKeyboardFocused || Session.IsReadOnly) return IntPtr.Zero;
        switch (message)
        {
            case WM_IME_SETCONTEXT:
                // Bit 31 asks for the default composition window, which would cover the text drawn here.
                handled = true;
                return DefWindowProcW(window, message, wParam, (IntPtr)((long)lParam & ~0x80000000L));
            case WM_IME_STARTCOMPOSITION:
                handled = true;
                if (!Session.Selection.IsEmpty) Execute(static s => s.DeleteSelection());
                _composition = new Composition(string.Empty, 0, []);
                EnsureCompositionVisible();
                break;
            case WM_IME_COMPOSITION:
                handled = true;
                OnComposition(window, (int)(long)lParam);
                break;
            case WM_IME_ENDCOMPOSITION:
                handled = true;
                SetComposition(null);
                break;
            case WM_IME_REQUEST when (long)wParam == IMR_QUERYCHARPOSITION && lParam != IntPtr.Zero:
                if (QueryPosition(lParam))
                {
                    handled = true;
                    return 1;
                }
                break;
            case WM_INPUTLANGCHANGE:
                CancelComposition();
                break;
        }
        return IntPtr.Zero;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    private void OnComposition(IntPtr window, int flags)
    {
        IntPtr context = ImmGetContext(window);
        if (context == IntPtr.Zero) return;
        try
        {
            if ((flags & GCS_RESULTSTR) != 0)
            {
                string result = Read(context, GCS_RESULTSTR);
                _composition = null;
                if (result.Length > 0) Execute(s => s.TypeText(result));
            }
            if ((flags & (GCS_COMPSTR | GCS_COMPATTR | GCS_CURSORPOS)) != 0)
            {
                string text = Read(context, GCS_COMPSTR);
                int caret = ImmGetCompositionStringW(context, GCS_CURSORPOS, null, 0) & 0xFFFF;
                SetComposition(new Composition(text, Math.Min(caret, text.Length), Clauses(context, text.Length)));
            }
            else if (flags == 0) SetComposition(null);
        }
        finally { ImmReleaseContext(window, context); }
    }

    private static byte[] ReadBytes(IntPtr context, int index)
    {
        int length = ImmGetCompositionStringW(context, index, null, 0);
        if (length <= 0) return [];
        byte[] buffer = new byte[length];
        ImmGetCompositionStringW(context, index, buffer, length);
        return buffer;
    }

    private static string Read(IntPtr context, int index) => System.Text.Encoding.Unicode.GetString(ReadBytes(context, index));

    private static List<(int, int, bool)> Clauses(IntPtr context, int length)
    {
        byte[] borders = ReadBytes(context, GCS_COMPCLAUSE), attributes = ReadBytes(context, GCS_COMPATTR);
        var clauses = new List<(int, int, bool)>();
        for (int i = 0; i + 8 <= borders.Length; i += 4)
        {
            int start = BitConverter.ToInt32(borders, i), end = BitConverter.ToInt32(borders, i + 4);
            if (start < 0 || end <= start || end > length) continue;
            // ATTR_TARGET_CONVERTED and ATTR_TARGET_NOTCONVERTED mark the clause the candidate list belongs to.
            clauses.Add((start, end - start, start < attributes.Length && attributes[start] is 1 or 3));
        }
        return clauses;
    }

    private void SetComposition(Composition? composition)
    {
        if (_composition is null && composition is null) return;
        _composition = composition;
        EnsureCompositionVisible();
    }

    /// <summary>Test entry that shows a composition as an input method would.</summary>
    internal void SimulateComposition(string? text, int caret = 0) => SetComposition(text is null ? null : new Composition(text, caret, []));

    private void EnsureCompositionVisible()
    {
        Invalidate();
        RevealCaret();
        RestartBlink();
    }

    private void CompleteComposition()
    {
        const int NI_COMPOSITIONSTR = 0x15, CPS_COMPLETE = 1;
        NotifyInputMethod(NI_COMPOSITIONSTR, CPS_COMPLETE);
    }

    private void CancelComposition()
    {
        const int NI_COMPOSITIONSTR = 0x15, CPS_CANCEL = 4;
        NotifyInputMethod(NI_COMPOSITIONSTR, CPS_CANCEL);
        SetComposition(null);
    }

    private void NotifyInputMethod(int action, int value)
    {
        if (_composition is null || _source is null) return;
        IntPtr context = ImmGetContext(_source.Handle);
        if (context == IntPtr.Zero) return;
        ImmNotifyIME(context, action, value, 0);
        ImmReleaseContext(_source.Handle, context);
    }

    private NativeRect ToDevice(Rect bounds, Visual root, bool toScreen)
    {
        var transform = TransformToAncestor(root);
        var target = _source!.CompositionTarget.TransformToDevice;
        var topLeft = target.Transform(transform.Transform(bounds.TopLeft));
        var bottomRight = target.Transform(transform.Transform(bounds.BottomRight));
        var offset = new NativePoint();
        if (toScreen) ClientToScreen(_source.Handle, ref offset);
        return new NativeRect { Left = (int)topLeft.X + offset.X, Top = (int)topLeft.Y + offset.Y, Right = (int)bottomRight.X + offset.X, Bottom = (int)bottomRight.Y + offset.Y };
    }

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr window, ref NativePoint point);

    private void MoveInputMethodWindow(Rect caret)
    {
        if (_source?.RootVisual is not { } root || !IsKeyboardFocused) return;
        IntPtr context = ImmGetContext(_source.Handle);
        if (context == IntPtr.Zero) return;
        var area = ToDevice(caret, root, false);
        var composition = new CompositionForm { Style = 2, Position = new NativePoint { X = area.Left, Y = area.Top } };
        ImmSetCompositionWindow(context, ref composition);
        // CFS_EXCLUDE keeps the candidate list off the line that is being typed.
        var candidates = new CandidateForm { Style = 0x80, Position = new NativePoint { X = area.Left, Y = area.Bottom }, Area = area with { Right = area.Left + 1 } };
        ImmSetCandidateWindow(context, ref candidates);
        ImmReleaseContext(_source.Handle, context);
    }

    private bool QueryPosition(IntPtr pointer)
    {
        if (_source?.RootVisual is not { } root || CaretBounds(Session.Caret, _caretAtLineEnd) is not { } bounds) return false;
        var query = Marshal.PtrToStructure<CharPosition>(pointer);
        var area = ToDevice(bounds, root, true);
        var document = ToDevice(new Rect(RenderSize), root, true);
        query.Position = new NativePoint { X = area.Left, Y = area.Top };
        query.LineHeight = area.Bottom - area.Top;
        query.Document = document;
        Marshal.StructureToPtr(query, pointer, false);
        return true;
    }
}
