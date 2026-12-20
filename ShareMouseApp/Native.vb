Imports System.Runtime.InteropServices

''' <summary>استدعاءات Win32 اللازمة للالتقاط (Hooks) والحقن (SendInput).</summary>
Friend Module Native

    Friend Delegate Function HookProc(nCode As Integer, wParam As IntPtr, lParam As IntPtr) As IntPtr

    Friend Const WH_KEYBOARD_LL As Integer = 13
    Friend Const WH_MOUSE_LL As Integer = 14

    Friend Const WM_MOUSEMOVE As Integer = &H200
    Friend Const WM_LBUTTONDOWN As Integer = &H201
    Friend Const WM_LBUTTONUP As Integer = &H202
    Friend Const WM_RBUTTONDOWN As Integer = &H204
    Friend Const WM_RBUTTONUP As Integer = &H205
    Friend Const WM_MBUTTONDOWN As Integer = &H207
    Friend Const WM_MBUTTONUP As Integer = &H208
    Friend Const WM_MOUSEWHEEL As Integer = &H20A
    Friend Const WM_XBUTTONDOWN As Integer = &H20B
    Friend Const WM_XBUTTONUP As Integer = &H20C
    Friend Const WM_MOUSEHWHEEL As Integer = &H20E
    Friend Const WM_KEYUP As Integer = &H101
    Friend Const WM_SYSKEYUP As Integer = &H105
    Friend Const WM_QUIT As UInteger = &H12UI
    Friend Const WM_CLIPBOARDUPDATE As Integer = &H31D

    Friend Const VK_LBUTTON As Integer = &H1
    Friend Const VK_ESCAPE As Integer = &H1B
    Friend Const VK_SCROLL As Integer = &H91

    Friend Const INPUT_MOUSE As UInteger = 0UI
    Friend Const INPUT_KEYBOARD As UInteger = 1UI

    Friend Const MOUSEEVENTF_LEFTDOWN As UInteger = &H2UI
    Friend Const MOUSEEVENTF_LEFTUP As UInteger = &H4UI
    Friend Const MOUSEEVENTF_RIGHTDOWN As UInteger = &H8UI
    Friend Const MOUSEEVENTF_RIGHTUP As UInteger = &H10UI
    Friend Const MOUSEEVENTF_MIDDLEDOWN As UInteger = &H20UI
    Friend Const MOUSEEVENTF_MIDDLEUP As UInteger = &H40UI
    Friend Const MOUSEEVENTF_XDOWN As UInteger = &H80UI
    Friend Const MOUSEEVENTF_XUP As UInteger = &H100UI
    Friend Const MOUSEEVENTF_WHEEL As UInteger = &H800UI
    Friend Const MOUSEEVENTF_HWHEEL As UInteger = &H1000UI

    Friend Const KEYEVENTF_EXTENDEDKEY As UInteger = &H1UI
    Friend Const KEYEVENTF_KEYUP As UInteger = &H2UI

    ''' <summary>وسم خاص لأحداثنا المُحقَنة داخلياً كي يتجاهلها خطاف shareMouse.</summary>
    Friend ReadOnly OwnExtraInfo As IntPtr = New IntPtr(&H53584D44)

    <StructLayout(LayoutKind.Sequential)>
    Friend Structure NativePoint
        Public X As Integer
        Public Y As Integer
    End Structure

    <StructLayout(LayoutKind.Sequential)>
    Friend Structure MSLLHOOKSTRUCT
        Public pt As NativePoint
        Public mouseData As UInteger
        Public flags As UInteger
        Public time As UInteger
        Public dwExtraInfo As IntPtr
    End Structure

    <StructLayout(LayoutKind.Sequential)>
    Friend Structure KBDLLHOOKSTRUCT
        Public vkCode As UInteger
        Public scanCode As UInteger
        Public flags As UInteger
        Public time As UInteger
        Public dwExtraInfo As IntPtr
    End Structure

    <StructLayout(LayoutKind.Sequential)>
    Friend Structure WinMsg
        Public hwnd As IntPtr
        Public message As UInteger
        Public wParam As IntPtr
        Public lParam As IntPtr
        Public time As UInteger
        Public pt As NativePoint
    End Structure

    <StructLayout(LayoutKind.Sequential)>
    Friend Structure MOUSEINPUT
        Public dx As Integer
        Public dy As Integer
        Public mouseData As UInteger
        Public dwFlags As UInteger
        Public time As UInteger
        Public dwExtraInfo As IntPtr
    End Structure

    <StructLayout(LayoutKind.Sequential)>
    Friend Structure KEYBDINPUT
        Public wVk As UShort
        Public wScan As UShort
        Public dwFlags As UInteger
        Public time As UInteger
        Public dwExtraInfo As IntPtr
    End Structure

    <StructLayout(LayoutKind.Explicit)>
    Friend Structure INPUTUNION
        <FieldOffset(0)> Public mi As MOUSEINPUT
        <FieldOffset(0)> Public ki As KEYBDINPUT
    End Structure

    <StructLayout(LayoutKind.Sequential)>
    Friend Structure INPUT
        Public type As UInteger
        Public u As INPUTUNION
    End Structure

    <DllImport("user32.dll", SetLastError:=True)>
    Friend Function SetWindowsHookEx(idHook As Integer, lpfn As HookProc, hMod As IntPtr, dwThreadId As UInteger) As IntPtr
    End Function

    <DllImport("user32.dll", SetLastError:=True)>
    Friend Function UnhookWindowsHookEx(hhk As IntPtr) As Boolean
    End Function

    <DllImport("user32.dll")>
    Friend Function CallNextHookEx(hhk As IntPtr, nCode As Integer, wParam As IntPtr, lParam As IntPtr) As IntPtr
    End Function

    <DllImport("kernel32.dll", CharSet:=CharSet.Unicode)>
    Friend Function GetModuleHandle(lpModuleName As String) As IntPtr
    End Function

    <DllImport("kernel32.dll")>
    Friend Function GetCurrentThreadId() As UInteger
    End Function

    <DllImport("user32.dll")>
    Friend Function GetMessage(ByRef lpMsg As WinMsg, hWnd As IntPtr, wMsgFilterMin As UInteger, wMsgFilterMax As UInteger) As Integer
    End Function

    <DllImport("user32.dll")>
    Friend Function PeekMessage(ByRef lpMsg As WinMsg, hWnd As IntPtr, wMsgFilterMin As UInteger, wMsgFilterMax As UInteger, wRemoveMsg As UInteger) As Boolean
    End Function

    <DllImport("user32.dll")>
    Friend Function TranslateMessage(ByRef lpMsg As WinMsg) As Boolean
    End Function

    <DllImport("user32.dll")>
    Friend Function DispatchMessage(ByRef lpMsg As WinMsg) As IntPtr
    End Function

    <DllImport("user32.dll")>
    Friend Function PostThreadMessage(idThread As UInteger, Msg As UInteger, wParam As IntPtr, lParam As IntPtr) As Boolean
    End Function

    <DllImport("user32.dll")>
    Friend Function SetCursorPos(x As Integer, y As Integer) As Boolean
    End Function

    <DllImport("user32.dll")>
    Friend Function GetCursorPos(ByRef lpPoint As NativePoint) As Boolean
    End Function

    <DllImport("user32.dll")>
    Friend Function GetAsyncKeyState(vKey As Integer) As Short
    End Function

    <DllImport("user32.dll", SetLastError:=True)>
    Friend Function SendInput(nInputs As UInteger, pInputs As INPUT(), cbSize As Integer) As UInteger
    End Function

    <DllImport("winmm.dll")>
    Friend Function timeBeginPeriod(uPeriod As UInteger) As UInteger
    End Function

    <DllImport("winmm.dll")>
    Friend Function timeEndPeriod(uPeriod As UInteger) As UInteger
    End Function

    <DllImport("user32.dll", SetLastError:=True)>
    Friend Function AddClipboardFormatListener(hwnd As IntPtr) As Boolean
    End Function

    <DllImport("user32.dll", SetLastError:=True)>
    Friend Function RemoveClipboardFormatListener(hwnd As IntPtr) As Boolean
    End Function

    <DllImport("user32.dll")>
    Friend Function SetProcessDPIAware() As Boolean
    End Function

    <DllImport("user32.dll", SetLastError:=True)>
    Friend Function SetLayeredWindowAttributes(hwnd As IntPtr, crKey As UInteger, bAlpha As Byte, dwFlags As UInteger) As Boolean
    End Function

    ''' <summary>حقن حدث ماوس (أزرار/عجلة).</summary>
    Friend Sub InjectMouse(flags As UInteger, data As UInteger)
        Dim inp(0) As INPUT
        inp(0).type = INPUT_MOUSE
        inp(0).u.mi.dwFlags = flags
        inp(0).u.mi.mouseData = data
        SendInput(1UI, inp, Marshal.SizeOf(GetType(INPUT)))
    End Sub

    ''' <summary>حقن حدث ماوس مُعلَّم بوسم داخلي يتجاهله الخطاف.</summary>
    Friend Sub InjectMouseTagged(flags As UInteger, data As UInteger)
        Dim inp(0) As INPUT
        inp(0).type = INPUT_MOUSE
        inp(0).u.mi.dwFlags = flags
        inp(0).u.mi.mouseData = data
        inp(0).u.mi.dwExtraInfo = OwnExtraInfo
        SendInput(1UI, inp, Marshal.SizeOf(GetType(INPUT)))
    End Sub

    ''' <summary>حقن حدث لوحة مفاتيح.</summary>
    Friend Sub InjectKey(vk As Integer, scan As Integer, isUp As Boolean, isExtended As Boolean)
        Dim inp(0) As INPUT
        inp(0).type = INPUT_KEYBOARD
        inp(0).u.ki.wVk = CUShort(vk And &HFFFF)
        inp(0).u.ki.wScan = CUShort(scan And &HFFFF)
        Dim f As UInteger = 0UI
        If isUp Then f = f Or KEYEVENTF_KEYUP
        If isExtended Then f = f Or KEYEVENTF_EXTENDEDKEY
        inp(0).u.ki.dwFlags = f
        SendInput(1UI, inp, Marshal.SizeOf(GetType(INPUT)))
    End Sub

    ''' <summary>حقن حدث لوحة مفاتيح مُعلَّم بوسم داخلي.</summary>
    Friend Sub InjectKeyTagged(vk As Integer, scan As Integer, isUp As Boolean, isExtended As Boolean)
        Dim inp(0) As INPUT
        inp(0).type = INPUT_KEYBOARD
        inp(0).u.ki.wVk = CUShort(vk And &HFFFF)
        inp(0).u.ki.wScan = CUShort(scan And &HFFFF)
        Dim f As UInteger = 0UI
        If isUp Then f = f Or KEYEVENTF_KEYUP
        If isExtended Then f = f Or KEYEVENTF_EXTENDEDKEY
        inp(0).u.ki.dwFlags = f
        inp(0).u.ki.dwExtraInfo = OwnExtraInfo
        SendInput(1UI, inp, Marshal.SizeOf(GetType(INPUT)))
    End Sub

    Friend Function ToU(v As Integer) As UInteger
        Return BitConverter.ToUInt32(BitConverter.GetBytes(v), 0)
    End Function

End Module
