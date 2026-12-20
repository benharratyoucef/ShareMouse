Imports System.Collections.Concurrent
Imports System.Diagnostics
Imports System.IO
Imports System.Net.Sockets
Imports System.Runtime.InteropServices
Imports System.Threading

''' <summary>
''' الحاسوب الأساسي: يلتقط الماوس/الكيبورد على مستوى النظام ويرسل الحركة عند عبور الحافة.
''' الـ Hooks تعمل في خيط مستقل حتى لا تتأثر بأي تأخير في الواجهة.
''' </summary>
Friend NotInheritable Class SenderEngine
    Public Event StatusChanged(text As String, level As Integer)
    Public Event RemoteChanged(active As Boolean)
    Public Event LatencyChanged(ms As Integer)
    Public Event ClipboardReceived(text As String)
    Public Event ClipboardRequested()
    Public Event Stopped()
    Public Event FileSendProgress(fileName As String, sent As Long, total As Long)
    Public Event FileSendCompleted(fileName As String)
    Public Event FileSendFailed(fileName As String, reason As String)
    Public Event FileReceiveProgress(fileName As String, done As Long, total As Long)
    Public Event FileReceiveCompleted(fileName As String, savedPath As String)
    Public Event FileReceiveFailed(fileName As String, reason As String)
    Public Event DragProgress(fileName As String, done As Long, total As Long)
    Public Event DragCompleted(stagingDirectory As String)
    Public Event DragFailed(reason As String)
    Public Event DragBegin(id As Integer, count As Integer, totalBytes As Long, side As ScreenSide, ratio As Double)
    Public Event DragCancelReceived(id As Integer)
    Public Event ClipboardFilesCopied(paths As String())
    Public Event ClipboardFilesReceived(paths As String(), stagingDir As String)

    Private Const ReturnMargin As Integer = 40

    Private ReadOnly mouseProc As HookProc
    Private ReadOnly kbdProc As HookProc
    Private hMouse As IntPtr = IntPtr.Zero
    Private hKbd As IntPtr = IntPtr.Zero
    Private hookThread As Thread
    Private hookThreadId As UInteger

    Private running As Boolean
    Private connected As Boolean
    Private connThread As Thread

    Private ip As String
    Private baseKey As Byte()
    Private side As ScreenSide

    Private ReadOnly stateLock As New Object()
    Private remoteActive As Boolean
    Private centerX As Integer
    Private centerY As Integer
    Private entryRatio As Double
    Private buttonsDown As Integer
    Private ReadOnly keysDown As New HashSet(Of Integer)()
    Private lastReturnTick As Integer

    Private pendingDx As Integer
    Private pendingDy As Integer
    Private ReadOnly queue As New ConcurrentQueue(Of Byte())()
    Private ReadOnly signal As New AutoResetEvent(False)

    Private ReadOnly fileSender As FileSender
    Private ReadOnly fileReceiver As FileReceiver
    Private dragBridge As DragBridge
    Private dragServer As DragTransferServer
    Private dragNextId As Integer
    Public Property MaxDragBytes As Long = 4294967296L

    Public Sub New()
        mouseProc = New HookProc(AddressOf MouseHook)
        kbdProc = New HookProc(AddressOf KeyboardHook)
        fileSender = New FileSender(Function(frame) SendFileFrame(frame))
        fileReceiver = New FileReceiver(Path.GetDirectoryName(Application.ExecutablePath))
        AddHandler fileSender.Progress, Sub(n As String, s As Long, t As Long) RaiseEvent FileSendProgress(n, s, t)
        AddHandler fileSender.Completed, Sub(n As String) RaiseEvent FileSendCompleted(n)
        AddHandler fileSender.Failed, Sub(n As String, r As String) RaiseEvent FileSendFailed(n, r)
        AddHandler fileReceiver.Progress, Sub(n As String, d As Long, t As Long) RaiseEvent FileReceiveProgress(n, d, t)
        AddHandler fileReceiver.Completed, Sub(n As String, p As String) RaiseEvent FileReceiveCompleted(n, p)
        AddHandler fileReceiver.Failed, Sub(n As String, r As String) RaiseEvent FileReceiveFailed(n, r)
    End Sub

    Public ReadOnly Property IsRunning As Boolean
        Get
            Return running
        End Get
    End Property

    Public ReadOnly Property IsConnected As Boolean
        Get
            Return connected
        End Get
    End Property

    ' ===================== التشغيل / الإيقاف =====================

    Public Sub Start(ipText As String, code As String, s As ScreenSide)
        StopAll()
        ip = ipText
        side = s
        baseKey = Crypto.DeriveKey(code)
        dragBridge = New DragBridge(ip, Wire.Port + Wire.DataPortOffset, baseKey, MaxDragBytes)
        AddHandler dragBridge.Progress, Sub(n As String, d As Long, t As Long) RaiseEvent DragProgress(n, d, t)
        AddHandler dragBridge.Completed, Sub() RaiseEvent DragCompleted(Nothing)
        AddHandler dragBridge.Failed, Sub(r As String) RaiseEvent DragFailed(r)
        DragBridge.CleanupOldStaging()
        dragServer = New DragTransferServer(Wire.Port + Wire.DataPortOffset, baseKey, DragBridge.StagingRoot)
        AddHandler dragServer.Progress, Sub(n As String, d As Long, t As Long) RaiseEvent DragProgress(n, d, t)
        AddHandler dragServer.Completed, Sub(d As String) RaiseEvent DragCompleted(d)
        AddHandler dragServer.Failed, Sub(r As String) RaiseEvent DragFailed(r)
        dragServer.Start()
        running = True
        lastReturnTick = Environment.TickCount
        If Not StartHooks() Then
            running = False
            RaiseEvent StatusChanged("❌ تعذر تثبيت التقاط الماوس/الكيبورد.", 2)
            RaiseEvent Stopped()
            Return
        End If
        connThread = New Thread(AddressOf ConnLoop)
        connThread.IsBackground = True
        connThread.Name = "SM-Connect"
        connThread.Priority = ThreadPriority.AboveNormal
        connThread.Start()
    End Sub

    Public Sub StopAll()
        Dim wasRunning = running
        running = False
        EndRemote(-1)
        Dim ch = currentChannel
        If ch IsNot Nothing Then ch.Close()
        StopHooks()
        signal.Set()
        fileSender.CancelAll("توقف الإرسال")
        fileReceiver.AbortPending("توقف الاستقبال")
        If dragBridge IsNot Nothing Then dragBridge.Cancel()
        If dragServer IsNot Nothing Then
            dragServer.StopAll()
            dragServer.Dispose()
            dragServer = Nothing
        End If
        If wasRunning Then RaiseEvent StatusChanged("⏹ متوقف.", 0)
    End Sub

    Public Sub SendClipboard(text As String)
        If Not connected OrElse String.IsNullOrEmpty(text) Then Return
        queue.Enqueue(Wire.Clip(text))
        signal.Set()
    End Sub

    ''' <summary>يرسل ملفات إلى الجهاز الثاني (يُحفظ ملفاً ملفاً).</summary>
    Public Sub SendFiles(paths As String())
        Dim ch = currentChannel
        fileSender.Enqueue(paths, connected AndAlso ch IsNot Nothing AndAlso ch.Alive)
    End Sub

    ''' <summary>يبدأ نقل ملفات السحب على قناة البيانات الثانية دون لمس قناة الماوس.</summary>
    Public Sub SendDragFiles(paths As String())
        If dragBridge Is Nothing Then Return
        dragBridge.BeginSend(paths, Interlocked.Increment(dragNextId))
    End Sub

    ''' <summary>يرسل ملفات من الحافظة إلى الجهاز الثاني عبر القناة الثانية.</summary>
    Public Sub SendClipboardFiles(paths As String())
        If dragBridge Is Nothing Then Return
        DragLog.Write("Clipboard files copy requested: " & paths.Length.ToString() & " files")
        dragBridge.BeginSend(paths, Interlocked.Increment(dragNextId))
    End Sub

    ''' <summary>يُخطر الجهاز الآخر ويبدأ نقل قائمة ملفات التقطها شريط الحافة.</summary>
    Public Sub BeginDragTransfer(paths As String(), edgeSide As ScreenSide, ratio As Double)
        Dim ch = currentChannel
        If Not connected OrElse ch Is Nothing OrElse Not ch.Alive OrElse dragBridge Is Nothing Then Return
        Dim id = Interlocked.Increment(dragNextId)
        Dim total As Long = 0
        For Each p In paths
            AddSize(p, total)
        Next
        Try
            ch.Send(Wire.DragBegin(id, paths.Length, total, edgeSide, ratio))
            DragLog.Write("DRAG_BEGIN sent id=" & id & " count=" & paths.Length & " bytes=" & total)
            dragBridge.BeginSend(paths, id)
            ' إلغاء سحب Explorer محلياً بنظافة مع ترك الزر الفيزيائي مضغوطاً للمستخدم.
            Native.InjectKeyTagged(VK_ESCAPE, 0, False, False)
            Native.InjectKeyTagged(VK_ESCAPE, 0, True, False)
            Native.InjectMouseTagged(MOUSEEVENTF_LEFTUP, 0UI)
        Catch ex As Exception
            DragLog.Write("BeginDragTransfer: " & ex.Message)
        End Try
    End Sub

    Private Shared Sub AddSize(path As String, ByRef total As Long)
        If Directory.Exists(path) Then
            For Each child In Directory.GetFileSystemEntries(path)
                AddSize(child, total)
            Next
        ElseIf File.Exists(path) Then
            total += New FileInfo(path).Length
        End If
    End Sub

    Public Sub CancelDrag()
        If dragBridge IsNot Nothing Then dragBridge.Cancel()
        Dim ch = currentChannel
        If connected AndAlso ch IsNot Nothing AndAlso ch.Alive Then
            Try
                ch.Send(Wire.DragCancel(0))
            Catch ex As Exception
                Debug.WriteLine(ex.Message)
            End Try
        End If
    End Sub

    Public Sub SendDragCancel(id As Integer)
        Dim ch = currentChannel
        If connected AndAlso ch IsNot Nothing AndAlso ch.Alive Then
            Try
                ch.Send(Wire.DragCancel(id))
            Catch ex As Exception
                Debug.WriteLine(ex.Message)
            End Try
        End If
    End Sub

    Private Function SendFileFrame(frame As Byte()) As Boolean
        Dim ch = currentChannel
        If Not connected OrElse ch Is Nothing OrElse Not ch.Alive Then Return False
        Try
            ch.Send(frame)
            Return True
        Catch ex As Exception
            System.Diagnostics.Debug.WriteLine("SendFileFrame: " & ex.Message)
            Return False
        End Try
    End Function

    Private Sub SendFileReply(frame As Byte())
        SendFileFrame(frame)
    End Sub

    ' ===================== الاتصال =====================

    Private currentChannel As SecureChannel

    Private Sub ConnLoop()
        While running
            Dim client As TcpClient = Nothing
            Dim ch As SecureChannel = Nothing
            Dim fatal As Boolean = False
            Try
                RaiseEvent StatusChanged("⏳ جاري الاتصال بـ " & ip & " ...", 0)
                client = New TcpClient()
                client.NoDelay = True
                Dim ar = client.BeginConnect(ip, Wire.Port, Nothing, Nothing)
                If Not ar.AsyncWaitHandle.WaitOne(3000) Then
                    client.Close()
                    Throw New TimeoutException("انتهت مهلة الاتصال (تأكد من IP ومن أن الحاسوب الثاني في وضع الاستقبال)")
                End If
                client.EndConnect(ar)

                ch = SecureChannel.ClientHandshake(client, baseKey, 5000)
                currentChannel = ch
                Dim junk As Byte() = Nothing
                While queue.TryDequeue(junk)
                End While
                Interlocked.Exchange(pendingDx, 0)
                Interlocked.Exchange(pendingDy, 0)
                connected = True
                RaiseEvent StatusChanged("🟢 متصل. حرّك الماوس إلى الحافة للعبور.", 1)
                RunSession(ch)
            Catch ex As AuthException
                RaiseEvent StatusChanged("❌ " & ex.Message & " — تأكد من الرمز المعروض في الحاسوب الثاني.", 2)
                fatal = True
            Catch ex As Exception
                If running Then RaiseEvent StatusChanged("🔴 " & ex.Message & " — إعادة المحاولة...", 2)
            Finally
                connected = False
                currentChannel = Nothing
                EndRemote(-1)
                fileSender.CancelAll("انقطع الاتصال")
                fileReceiver.AbortPending("انقطع الاتصال")
                If ch IsNot Nothing Then ch.Close()
                If client IsNot Nothing Then
                    Try
                        client.Close()
                    Catch
                    End Try
                End If
            End Try
            If fatal Then
                running = False
                StopHooks()
                RaiseEvent Stopped()
                Exit While
            End If
            Dim waited As Integer = 0
            While running AndAlso waited < 1500
                Thread.Sleep(100)
                waited += 100
            End While
        End While
    End Sub

    Private Sub RunSession(ch As SecureChannel)
        Dim reader As New Thread(Sub() ReaderLoop(ch))
        reader.IsBackground = True
        reader.Name = "SM-Reader"
        reader.Start()
        Dim lastPing As Integer = Environment.TickCount - 1000
        Try
            While running AndAlso ch.Alive
                signal.WaitOne(250)
                FlushMove()
                Dim m As Byte() = Nothing
                While queue.TryDequeue(m)
                    ch.Send(m)
                End While
                Dim nowT = Environment.TickCount
                If nowT - lastPing >= 1000 Then
                    ch.Send(Wire.Ping(nowT))
                    lastPing = nowT
                End If
            End While
        Finally
            ch.Close()
        End Try
    End Sub

    Private Sub ReaderLoop(ch As SecureChannel)
        Try
            While running AndAlso ch.Alive
                Dim p = ch.Receive()
                If p Is Nothing OrElse p.Length = 0 Then Exit While
                Select Case p(0)
                    Case Wire.T_PONG
                        RaiseEvent LatencyChanged(Environment.TickCount - BitConverter.ToInt32(p, 1))
                    Case Wire.T_LEAVE
                        EndRemote(Wire.ReadRatio(p, 1))
                    Case Wire.T_CLIP
                        RaiseEvent ClipboardReceived(Wire.ReadText(p))
                    Case Wire.T_FILE_START, Wire.T_FILE_DATA, Wire.T_FILE_END, Wire.T_FILE_ERR
                        fileReceiver.Process(p, AddressOf SendFileReply)
                        If p(0) = Wire.T_FILE_ERR Then fileSender.HandlePeerError(p)
                    Case Wire.T_FILE_ACK
                        fileSender.HandlePeerError(p)
                    Case Wire.T_DRAG_BEGIN
                        If p.Length >= 20 Then
                            RaiseEvent DragBegin(Wire.DragId(p), Wire.DragCount(p), Wire.DragTotal(p), Wire.DragSide(p), Wire.DragRatio(p))
                        End If
                    Case Wire.T_DRAG_CANCEL
                        dragBridge.Cancel()
                        If dragServer IsNot Nothing Then dragServer.StopAll()
                        RaiseEvent DragCancelReceived(Wire.DragId(p))
                End Select
            End While
        Catch
        End Try
        ch.Close()
    End Sub

    ' ===================== خيط الـ Hooks =====================

    Private Function StartHooks() As Boolean
        If hookThread IsNot Nothing Then Return True
        Dim ready As New ManualResetEvent(False)
        Dim ok As Boolean = False
        hookThread = New Thread(Sub() HookThreadMain(ready))
        hookThread.IsBackground = True
        hookThread.Name = "SM-Hooks"
        hookThread.Priority = ThreadPriority.Highest
        hookThread.Start()
        ready.WaitOne(3000)
        ok = (hMouse <> IntPtr.Zero AndAlso hKbd <> IntPtr.Zero)
        If Not ok Then StopHooks()
        Return ok
    End Function

    Private Sub HookThreadMain(ready As ManualResetEvent)
        Dim m As WinMsg
        PeekMessage(m, IntPtr.Zero, 0UI, 0UI, 0UI)      ' إنشاء طابور الرسائل
        hookThreadId = GetCurrentThreadId()
        Dim hm = GetModuleHandle(Nothing)
        hMouse = SetWindowsHookEx(WH_MOUSE_LL, mouseProc, hm, 0UI)
        hKbd = SetWindowsHookEx(WH_KEYBOARD_LL, kbdProc, hm, 0UI)
        ready.Set()
        If hMouse = IntPtr.Zero OrElse hKbd = IntPtr.Zero Then
            If hMouse <> IntPtr.Zero Then UnhookWindowsHookEx(hMouse)
            If hKbd <> IntPtr.Zero Then UnhookWindowsHookEx(hKbd)
            hMouse = IntPtr.Zero
            hKbd = IntPtr.Zero
            Return
        End If
        While GetMessage(m, IntPtr.Zero, 0UI, 0UI) > 0
            TranslateMessage(m)
            DispatchMessage(m)
        End While
        UnhookWindowsHookEx(hMouse)
        UnhookWindowsHookEx(hKbd)
        hMouse = IntPtr.Zero
        hKbd = IntPtr.Zero
    End Sub

    Private Sub StopHooks()
        Dim t = hookThread
        hookThread = Nothing
        If t Is Nothing Then Return
        If hookThreadId <> 0UI Then PostThreadMessage(hookThreadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero)
        t.Join(1000)
    End Sub

    Private Function MouseHook(nCode As Integer, wParam As IntPtr, lParam As IntPtr) As IntPtr
        If nCode >= 0 Then
            Try
                Dim h = CType(Marshal.PtrToStructure(lParam, GetType(MSLLHOOKSTRUCT)), MSLLHOOKSTRUCT)
                If HandleMouse(wParam.ToInt32(), h) Then Return New IntPtr(1)
            Catch
            End Try
        End If
        Return CallNextHookEx(hMouse, nCode, wParam, lParam)
    End Function

    Private Function KeyboardHook(nCode As Integer, wParam As IntPtr, lParam As IntPtr) As IntPtr
        If nCode >= 0 Then
            Try
                Dim k = CType(Marshal.PtrToStructure(lParam, GetType(KBDLLHOOKSTRUCT)), KBDLLHOOKSTRUCT)
                If HandleKey(wParam.ToInt32(), k) Then Return New IntPtr(1)
            Catch
            End Try
        End If
        Return CallNextHookEx(hKbd, nCode, wParam, lParam)
    End Function

    ' ===================== منطق الماوس =====================

    Private Function AtEdge(pt As NativePoint) As Boolean
        Dim vs = SystemInformation.VirtualScreen
        Select Case side
            Case ScreenSide.Right : Return pt.X >= vs.Right - 1
            Case ScreenSide.Left : Return pt.X <= vs.Left
            Case ScreenSide.Top : Return pt.Y <= vs.Top
            Case Else : Return pt.Y >= vs.Bottom - 1
        End Select
    End Function

    ''' <summary>يعيد True إذا يجب ابتلاع الحدث (عدم وصوله للنظام المحلي).</summary>
    Private Function HandleMouse(msg As Integer, h As MSLLHOOKSTRUCT) As Boolean
        If (h.flags And 1UI) <> 0UI Then Return False   ' حدث مُحقَن من برنامج آخر
        If h.dwExtraInfo = Native.OwnExtraInfo Then Return False ' حقن داخلي مُعلَّم
        SyncLock stateLock
            If Not remoteActive Then
                If msg = WM_MOUSEMOVE AndAlso connected AndAlso (Environment.TickCount - lastReturnTick) > 400 Then
                    ' لا نعبر أثناء السحب (زر الفأرة الأيسر مضغوط)
                    If AtEdge(h.pt) AndAlso GetAsyncKeyState(VK_LBUTTON) >= 0 Then
                        BeginRemote(h.pt)
                        Return True
                    End If
                End If
                Return False
            End If

            Select Case msg
                Case WM_MOUSEMOVE
                    Dim dx = h.pt.X - centerX
                    Dim dy = h.pt.Y - centerY
                    If (dx <> 0 OrElse dy <> 0) AndAlso Math.Abs(dx) < 4000 AndAlso Math.Abs(dy) < 4000 Then
                        Interlocked.Add(pendingDx, dx)
                        Interlocked.Add(pendingDy, dy)
                        signal.Set()
                    End If
                    Return True
                Case WM_LBUTTONDOWN : Return ButtonEvent(1, True)
                Case WM_LBUTTONUP : Return ButtonEvent(1, False)
                Case WM_RBUTTONDOWN : Return ButtonEvent(2, True)
                Case WM_RBUTTONUP : Return ButtonEvent(2, False)
                Case WM_MBUTTONDOWN : Return ButtonEvent(3, True)
                Case WM_MBUTTONUP : Return ButtonEvent(3, False)
                Case WM_XBUTTONDOWN, WM_XBUTTONUP
                    Dim which = CInt((h.mouseData >> 16) And 65535UI)
                    Return ButtonEvent(If(which = 1, 4, 5), msg = WM_XBUTTONDOWN)
                Case WM_MOUSEWHEEL
                    EnqueueNow(Wire.Wheel(0, WheelDelta(h.mouseData)))
                    Return True
                Case WM_MOUSEHWHEEL
                    EnqueueNow(Wire.Wheel(WheelDelta(h.mouseData), 0))
                    Return True
            End Select
            Return True
        End SyncLock
    End Function

    Private Shared Function WheelDelta(data As UInteger) As Integer
        Dim v = CInt((data >> 16) And 65535UI)
        If v > 32767 Then v -= 65536
        Return v
    End Function

    Private Function ButtonEvent(id As Integer, down As Boolean) As Boolean
        Dim bit = 1 << (id - 1)
        If down Then
            buttonsDown = buttonsDown Or bit
        Else
            If (buttonsDown And bit) = 0 Then Return False   ' زر ضُغط قبل العبور: دعه يُرفع محلياً
            buttonsDown = buttonsDown And Not bit
        End If
        EnqueueNow(Wire.Button(CByte(id), down))
        Return True
    End Function

    Private Function HandleKey(msg As Integer, k As KBDLLHOOKSTRUCT) As Boolean
        If (k.flags And &H10UI) <> 0UI Then Return False   ' مُحقَن
        If k.dwExtraInfo = Native.OwnExtraInfo Then Return False ' حقن داخلي مُعلَّم
        SyncLock stateLock
            If Not remoteActive Then Return False
            Dim isUp = (msg = WM_KEYUP OrElse msg = WM_SYSKEYUP)
            Dim vk = CInt(k.vkCode)

            ' Scroll Lock: عودة طارئة فقط عند الحاجة
            If vk = VK_SCROLL Then
                If Not isUp Then EndRemote(-1)
                Return True
            End If

            If isUp Then
                If Not keysDown.Remove(vk) Then Return False   ' مفتاح ضُغط قبل العبور
            Else
                keysDown.Add(vk)
            End If
            EnqueueNow(Wire.Key(vk, CInt(k.scanCode), isUp, (k.flags And 1UI) <> 0UI))
            Return True
        End SyncLock
    End Function

    ' ===================== العبور والعودة =====================

    Private Sub BeginRemote(pt As NativePoint)
        Dim vs = SystemInformation.VirtualScreen
        Dim ratio As Double
        If side = ScreenSide.Right OrElse side = ScreenSide.Left Then
            ratio = (pt.Y - vs.Top) / CDbl(Math.Max(1, vs.Height - 1))
        Else
            ratio = (pt.X - vs.Left) / CDbl(Math.Max(1, vs.Width - 1))
        End If
        entryRatio = Math.Max(0.0, Math.Min(1.0, ratio))

        Dim pb = Screen.PrimaryScreen.Bounds
        centerX = pb.Left + pb.Width \ 2
        centerY = pb.Top + pb.Height \ 2

        Interlocked.Exchange(pendingDx, 0)
        Interlocked.Exchange(pendingDy, 0)
        buttonsDown = 0
        keysDown.Clear()
        remoteActive = True
        SetCursorPos(centerX, centerY)

        queue.Enqueue(Wire.Enter(side, entryRatio))
        signal.Set()
        RaiseEvent RemoteChanged(True)
        RaiseEvent ClipboardRequested()
    End Sub

    ''' <summary>إنهاء التحكم بالجهاز البعيد وإعادة المؤشر للجهاز المحلي (ratio سالب = نفس مكان الدخول).</summary>
    Public Sub EndRemote(ratio As Double)
        SyncLock stateLock
            If Not remoteActive Then Return
            remoteActive = False
            Interlocked.Exchange(pendingDx, 0)
            Interlocked.Exchange(pendingDy, 0)
            If connected Then
                queue.Enqueue(Wire.Release())
                signal.Set()
            End If
            buttonsDown = 0
            keysDown.Clear()
            If ratio < 0 Then ratio = entryRatio
            ratio = Math.Max(0.0, Math.Min(1.0, ratio))

            Dim vs = SystemInformation.VirtualScreen
            Dim x As Integer, y As Integer
            Select Case side
                Case ScreenSide.Right
                    x = vs.Right - 1 - ReturnMargin
                    y = vs.Top + CInt(ratio * (vs.Height - 1))
                Case ScreenSide.Left
                    x = vs.Left + ReturnMargin
                    y = vs.Top + CInt(ratio * (vs.Height - 1))
                Case ScreenSide.Top
                    y = vs.Top + ReturnMargin
                    x = vs.Left + CInt(ratio * (vs.Width - 1))
                Case Else
                    y = vs.Bottom - 1 - ReturnMargin
                    x = vs.Left + CInt(ratio * (vs.Width - 1))
            End Select
            SetCursorPos(x, y)
            lastReturnTick = Environment.TickCount
        End SyncLock
        RaiseEvent RemoteChanged(False)
    End Sub

    Private Sub FlushMove()
        Dim dx = Interlocked.Exchange(pendingDx, 0)
        Dim dy = Interlocked.Exchange(pendingDy, 0)
        If dx <> 0 OrElse dy <> 0 Then queue.Enqueue(Wire.Move(dx, dy))
    End Sub

    Private Sub EnqueueNow(m As Byte())
        FlushMove()
        If queue.Count < 20000 Then queue.Enqueue(m)
        signal.Set()
    End Sub
End Class
