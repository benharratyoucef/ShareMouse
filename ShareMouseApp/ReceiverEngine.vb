Imports System.IO
Imports System.Linq
Imports System.Net
Imports System.Net.Sockets
Imports System.Threading

''' <summary>الحاسوب الثاني: يستقبل الحركة ويحقنها، ويُعيد التحكم تلقائياً عند الوصول للحافة المقابلة.</summary>
Friend NotInheritable Class ReceiverEngine
    Public Event StatusChanged(text As String, level As Integer)
    Public Event ActiveChanged(active As Boolean)
    Public Event ClipboardReceived(text As String)
    Public Event ClipboardRequested()
    Public Event Stopped()
    Public Event FileSendProgress(fileName As String, sent As Long, total As Long)
    Public Event FileSendCompleted(fileName As String)
    Public Event FileSendFailed(fileName As String, reason As String)
    Public Event FileReceiveProgress(fileName As String, done As Long, total As Long)
    Public Event FileReceiveCompleted(fileName As String, savedPath As String)
    Public Event FileReceiveFailed(fileName As String, reason As String)

    Private Const EntryMargin As Integer = 6

    Private listener As TcpListener
    Private running As Boolean
    Private acceptThread As Thread
    Private baseKey As Byte()
    Private current As SecureChannel
    Private ReadOnly chLock As New Object()

    ' حالة الحقن
    Private active As Boolean
    Private entrySide As ScreenSide
    Private posX As Integer
    Private posY As Integer
    Private lastX As Integer
    Private lastY As Integer
    Private enterTick As Integer
    Private buttonsDown As Integer
    Private ReadOnly keysDown As New Dictionary(Of Integer, Integer)()   ' vk -> (scan << 1) | ext

    Private ReadOnly fileSender As FileSender
    Private ReadOnly fileReceiver As FileReceiver

    Public Sub New()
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
            SyncLock chLock
                Return current IsNot Nothing AndAlso current.Alive
            End SyncLock
        End Get
    End Property

    Public Sub Start(code As String)
        StopAll()
        baseKey = Crypto.DeriveKey(code)
        Try
            listener = New TcpListener(IPAddress.Any, Wire.Port)
            listener.Start()
        Catch ex As Exception
            RaiseEvent StatusChanged("❌ تعذر فتح المنفذ " & Wire.Port & ": " & ex.Message, 2)
            RaiseEvent Stopped()
            Return
        End Try
        running = True
        acceptThread = New Thread(AddressOf AcceptLoop)
        acceptThread.IsBackground = True
        acceptThread.Name = "SM-Accept"
        acceptThread.Start()
        RaiseEvent StatusChanged("🟢 جاهز — في انتظار الحاسوب الأساسي...", 1)
    End Sub

    Public Sub StopAll()
        Dim was = running
        running = False
        Try
            If listener IsNot Nothing Then listener.Stop()
        Catch
        End Try
        listener = Nothing
        SyncLock chLock
            If current IsNot Nothing Then current.Close()
        End SyncLock
        fileSender.CancelAll("توقف الإرسال")
        fileReceiver.AbortPending("توقف الاستقبال")
        If was Then RaiseEvent StatusChanged("⏹ متوقف.", 0)
    End Sub

    ''' <summary>يرسل ملفات إلى الحاسوب الأساسي (يُحفظ ملفاً ملفاً).</summary>
    Public Sub SendFiles(paths As String())
        Dim ch As SecureChannel
        SyncLock chLock
            ch = current
        End SyncLock
        fileSender.Enqueue(paths, ch IsNot Nothing AndAlso ch.Alive)
    End Sub

    Private Function SendFileFrame(frame As Byte()) As Boolean
        Dim ch As SecureChannel
        SyncLock chLock
            ch = current
        End SyncLock
        If ch Is Nothing OrElse Not ch.Alive Then Return False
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

    Public Sub SendClipboard(text As String)
        Dim ch As SecureChannel
        SyncLock chLock
            ch = current
        End SyncLock
        If ch Is Nothing OrElse String.IsNullOrEmpty(text) Then Return
        Try
            ch.Send(Wire.Clip(text))
        Catch
        End Try
    End Sub

    Private Sub AcceptLoop()
        While running
            Try
                Dim c = listener.AcceptTcpClient()
                c.NoDelay = True
                Dim t As New Thread(Sub() HandleClient(c))
                t.IsBackground = True
                t.Name = "SM-Session"
                t.Priority = ThreadPriority.AboveNormal
                t.Start()
            Catch
                If Not running Then Exit While
                Thread.Sleep(100)
            End Try
        End While
    End Sub

    Private Sub HandleClient(c As TcpClient)
        Dim ch As SecureChannel = Nothing
        Dim registered As Boolean = False
        Try
            ch = SecureChannel.ServerHandshake(c, baseKey, 8000)
            fileReceiver.AbortPending("بدأ اتصال جديد")
            fileSender.CancelAll("بدأ اتصال جديد")
            SyncLock chLock
                If current IsNot Nothing Then current.Close()
                current = ch
            End SyncLock
            registered = True
            RaiseEvent StatusChanged("🟢 متصل بالحاسوب الأساسي (" & ch.RemoteAddress & ") — حرّك الماوس عبر الحافة.", 1)
            While running AndAlso ch.Alive
                Dim p = ch.Receive()
                Process(p, ch)
            End While
        Catch ex As AuthException
            RaiseEvent StatusChanged("⚠️ محاولة اتصال برمز خاطئ.", 2)
        Catch
        Finally
            Try
                ReleaseAll()
            Catch
            End Try
            If registered Then
                Dim wasCurrent As Boolean = False
                SyncLock chLock
                    If current Is ch Then
                        current = Nothing
                        wasCurrent = True
                    End If
                End SyncLock
                If wasCurrent Then
                    fileSender.CancelAll("انقطع الاتصال")
                    fileReceiver.AbortPending("انقطع الاتصال")
                End If
                If running Then RaiseEvent StatusChanged("🟡 انقطع الاتصال — في انتظار الحاسوب الأساسي...", 0)
            End If
            If ch IsNot Nothing Then
                ch.Close()
            Else
                Try
                    c.Close()
                Catch
                End Try
            End If
        End Try
    End Sub

    Private Sub Process(p As Byte(), ch As SecureChannel)
        If p.Length = 0 Then Return
        Select Case p(0)
            Case Wire.T_MOVE
                If p.Length >= 5 Then ApplyMove(BitConverter.ToInt16(p, 1), BitConverter.ToInt16(p, 3), ch)
            Case Wire.T_BTN
                If p.Length >= 3 Then ApplyButton(p(1), p(2) <> 0)
            Case Wire.T_WHEEL
                If p.Length >= 5 AndAlso active Then
                    Dim wx = BitConverter.ToInt16(p, 1)
                    Dim wy = BitConverter.ToInt16(p, 3)
                    If wy <> 0 Then InjectMouse(MOUSEEVENTF_WHEEL, ToU(wy))
                    If wx <> 0 Then InjectMouse(MOUSEEVENTF_HWHEEL, ToU(wx))
                End If
            Case Wire.T_KEY
                If p.Length >= 6 Then ApplyKey(BitConverter.ToUInt16(p, 1), BitConverter.ToUInt16(p, 3), p(5))
            Case Wire.T_ENTER
                If p.Length >= 4 Then EnterFrom(CType(p(1), ScreenSide), Wire.ReadRatio(p, 2))
            Case Wire.T_RELEASE
                ReleaseAll()
                If active Then
                    active = False
                    RaiseEvent ActiveChanged(False)
                End If
            Case Wire.T_PING
                If p.Length >= 5 Then ch.Send(Wire.Pong(BitConverter.ToInt32(p, 1)))
            Case Wire.T_CLIP
                RaiseEvent ClipboardReceived(Wire.ReadText(p))
            Case Wire.T_FILE_START, Wire.T_FILE_DATA, Wire.T_FILE_END, Wire.T_FILE_ERR
                fileReceiver.Process(p, AddressOf SendFileReply)
                If p(0) = Wire.T_FILE_ERR Then fileSender.HandlePeerError(p)
            Case Wire.T_FILE_ACK
                fileSender.HandlePeerError(p)
        End Select
    End Sub

    ' ---------- الدخول ----------
    Private Sub EnterFrom(senderSide As ScreenSide, ratio As Double)
        Dim vs = SystemInformation.VirtualScreen
        Dim x As Integer, y As Integer
        Select Case senderSide
            Case ScreenSide.Right        ' الثاني على يمين الأساسي → ندخل من يسار هذا الجهاز
                x = vs.Left + EntryMargin
                y = vs.Top + CInt(ratio * (vs.Height - 1))
            Case ScreenSide.Left
                x = vs.Right - 1 - EntryMargin
                y = vs.Top + CInt(ratio * (vs.Height - 1))
            Case ScreenSide.Top          ' الثاني فوق الأساسي → ندخل من أسفل هذا الجهاز
                y = vs.Bottom - 1 - EntryMargin
                x = vs.Left + CInt(ratio * (vs.Width - 1))
            Case Else
                y = vs.Top + EntryMargin
                x = vs.Left + CInt(ratio * (vs.Width - 1))
        End Select
        entrySide = senderSide
        posX = x
        posY = y
        SetCursorPos(x, y)
        lastX = x
        lastY = y
        enterTick = Environment.TickCount
        If Not active Then
            active = True
            RaiseEvent ActiveChanged(True)
        End If
    End Sub

    ' ---------- الحركة + اكتشاف العودة ----------
    Private Sub ApplyMove(dx As Integer, dy As Integer, ch As SecureChannel)
        If Not active Then Return
        Dim cur As NativePoint
        GetCursorPos(cur)
        ' إذا حرّك المستخدم فأرة هذا الجهاز بنفسه نعيد المزامنة
        If Math.Abs(cur.X - lastX) > 3 OrElse Math.Abs(cur.Y - lastY) > 3 Then
            posX = cur.X
            posY = cur.Y
        End If
        Dim nx = posX + dx
        Dim ny = posY + dy
        Dim vs = SystemInformation.VirtualScreen

        If Environment.TickCount - enterTick > 300 Then
            Dim leave As Boolean = False
            Dim ratio As Double = 0.5
            Select Case entrySide
                Case ScreenSide.Right
                    If nx < vs.Left Then leave = True : ratio = (ny - vs.Top) / CDbl(Math.Max(1, vs.Height - 1))
                Case ScreenSide.Left
                    If nx > vs.Right - 1 Then leave = True : ratio = (ny - vs.Top) / CDbl(Math.Max(1, vs.Height - 1))
                Case ScreenSide.Top
                    If ny > vs.Bottom - 1 Then leave = True : ratio = (nx - vs.Left) / CDbl(Math.Max(1, vs.Width - 1))
                Case Else
                    If ny < vs.Top Then leave = True : ratio = (nx - vs.Left) / CDbl(Math.Max(1, vs.Width - 1))
            End Select
            If leave Then
                active = False
                ReleaseAll()
                ch.Send(Wire.Leave(Math.Max(0.0, Math.Min(1.0, ratio))))
                RaiseEvent ActiveChanged(False)
                RaiseEvent ClipboardRequested()
                Return
            End If
        End If

        posX = Math.Max(vs.Left, Math.Min(vs.Right - 1, nx))
        posY = Math.Max(vs.Top, Math.Min(vs.Bottom - 1, ny))
        SetCursorPos(posX, posY)
        lastX = posX
        lastY = posY
    End Sub

    ' ---------- الأزرار والمفاتيح ----------
    Private Sub ApplyButton(id As Integer, down As Boolean)
        If Not active Then Return
        Dim bit = 1 << (id - 1)
        If down Then
            buttonsDown = buttonsDown Or bit
        Else
            buttonsDown = buttonsDown And Not bit
        End If
        Select Case id
            Case 1 : InjectMouse(If(down, MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP), 0UI)
            Case 2 : InjectMouse(If(down, MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP), 0UI)
            Case 3 : InjectMouse(If(down, MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP), 0UI)
            Case 4 : InjectMouse(If(down, MOUSEEVENTF_XDOWN, MOUSEEVENTF_XUP), 1UI)
            Case 5 : InjectMouse(If(down, MOUSEEVENTF_XDOWN, MOUSEEVENTF_XUP), 2UI)
        End Select
    End Sub

    Private Sub ApplyKey(vk As Integer, scan As Integer, flags As Integer)
        If Not active Then Return
        Dim isUp = (flags And 1) <> 0
        Dim isExt = (flags And 2) <> 0
        If isUp Then
            keysDown.Remove(vk)
        Else
            keysDown(vk) = (scan << 1) Or If(isExt, 1, 0)
        End If
        InjectKey(vk, scan, isUp, isExt)
    End Sub

    ''' <summary>تحرير كل المفاتيح/الأزرار المضغوطة لمنع التعليق.</summary>
    Private Sub ReleaseAll()
        For Each kv In keysDown.ToArray()
            InjectKey(kv.Key, kv.Value >> 1, True, (kv.Value And 1) <> 0)
        Next
        keysDown.Clear()
        If (buttonsDown And 1) <> 0 Then InjectMouse(MOUSEEVENTF_LEFTUP, 0UI)
        If (buttonsDown And 2) <> 0 Then InjectMouse(MOUSEEVENTF_RIGHTUP, 0UI)
        If (buttonsDown And 4) <> 0 Then InjectMouse(MOUSEEVENTF_MIDDLEUP, 0UI)
        If (buttonsDown And 8) <> 0 Then InjectMouse(MOUSEEVENTF_XUP, 1UI)
        If (buttonsDown And 16) <> 0 Then InjectMouse(MOUSEEVENTF_XUP, 2UI)
        buttonsDown = 0
    End Sub
End Class
