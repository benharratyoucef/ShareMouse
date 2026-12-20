Option Strict On
Option Explicit On

Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.IO
Imports System.Net
Imports System.Net.Sockets
Imports System.Runtime.InteropServices
Imports System.Security.Cryptography
Imports System.Text
Imports System.Threading

''' <summary>بروتوكول قناة البيانات الثانية. منفصل تماماً عن قناة الماوس.</summary>
Friend Module DragWire
    Friend Const Offer As Byte = 1
    Friend Const Accept As Byte = 2
    Friend Const Chunk As Byte = 3
    Friend Const Ack As Byte = 4
    Friend Const FileEnd As Byte = 5
    Friend Const FileDone As Byte = 6
    Friend Const AllDone As Byte = 7
    Friend Const Cancel As Byte = 8
    Friend Const ErrMsg As Byte = 9

    Friend Const ChunkSize As Integer = 262144      ' 256 KB
    Friend Const WindowSize As Long = 1048576       ' 1 MB
    Friend Const AckStep As Long = 262144           ' 256 KB
    Friend Const IdleTimeoutMs As Integer = 30000
End Module

Friend NotInheritable Class DragEntry
    Public Property RelPath As String = ""
    Public Property Size As Long = 0
    Public Property IsDir As Boolean = False
    Public Property MTime As Long = 0
    Public Property SourcePath As String = ""
End Class

Friend Module DragProtocol
    Friend Function OfferFrame(id As Integer, entries As List(Of DragEntry), total As Long) As Byte()
        Dim ms As New MemoryStream()
        ms.WriteByte(DragWire.Offer)
        WriteI32(ms, id)
        WriteI32(ms, entries.Count)
        WriteI64(ms, total)
        For Each e In entries
            Dim rel = Encoding.UTF8.GetBytes(If(e.RelPath, ""))
            If rel.Length > 8192 Then Throw New IOException("مسار طويل جداً")
            WriteI16(ms, CShort(rel.Length))
            ms.Write(rel, 0, rel.Length)
            WriteI64(ms, e.Size)
            ms.WriteByte(If(e.IsDir, CByte(1), CByte(0)))
            WriteI64(ms, e.MTime)
        Next
        Return ms.ToArray()
    End Function

    Friend Function ChunkFrame(id As Integer, index As Integer, offset As Long, buf As Byte(), count As Integer) As Byte()
        Dim b(21 + count - 1) As Byte
        b(0) = DragWire.Chunk
        Buffer.BlockCopy(BitConverter.GetBytes(id), 0, b, 1, 4)
        Buffer.BlockCopy(BitConverter.GetBytes(index), 0, b, 5, 4)
        Buffer.BlockCopy(BitConverter.GetBytes(offset), 0, b, 9, 8)
        Buffer.BlockCopy(BitConverter.GetBytes(count), 0, b, 17, 4)
        If count > 0 Then Buffer.BlockCopy(buf, 0, b, 21, count)
        Return b
    End Function

    Friend Function AckFrame(id As Integer, index As Integer, done As Long) As Byte()
        Dim b(16) As Byte
        b(0) = DragWire.Ack
        Buffer.BlockCopy(BitConverter.GetBytes(id), 0, b, 1, 4)
        Buffer.BlockCopy(BitConverter.GetBytes(index), 0, b, 5, 4)
        Buffer.BlockCopy(BitConverter.GetBytes(done), 0, b, 9, 8)
        Return b
    End Function

    Friend Function FileEndFrame(id As Integer, index As Integer, hash As Byte()) As Byte()
        Dim b(40) As Byte
        b(0) = DragWire.FileEnd
        Buffer.BlockCopy(BitConverter.GetBytes(id), 0, b, 1, 4)
        Buffer.BlockCopy(BitConverter.GetBytes(index), 0, b, 5, 4)
        If hash IsNot Nothing AndAlso hash.Length >= 32 Then Buffer.BlockCopy(hash, 0, b, 9, 32)
        Return b
    End Function

    Friend Function SimpleFrame(kind As Byte, id As Integer) As Byte()
        Dim b(4) As Byte
        b(0) = kind
        Buffer.BlockCopy(BitConverter.GetBytes(id), 0, b, 1, 4)
        Return b
    End Function

    Friend Function AcceptFrame(id As Integer) As Byte()
        Return SimpleFrame(DragWire.Accept, id)
    End Function

    Friend Function DoneFrame(id As Integer, index As Integer) As Byte()
        Dim b(8) As Byte
        b(0) = DragWire.FileDone
        Buffer.BlockCopy(BitConverter.GetBytes(id), 0, b, 1, 4)
        Buffer.BlockCopy(BitConverter.GetBytes(index), 0, b, 5, 4)
        Return b
    End Function

    Friend Function ErrorFrame(id As Integer, message As String) As Byte()
        Dim m = Encoding.UTF8.GetBytes(If(message, ""))
        If m.Length > 1024 Then Array.Resize(m, 1024)
        Dim b(5 + m.Length - 1) As Byte
        b(0) = DragWire.ErrMsg
        Buffer.BlockCopy(BitConverter.GetBytes(id), 0, b, 1, 4)
        If m.Length > 0 Then Buffer.BlockCopy(m, 0, b, 5, m.Length)
        Return b
    End Function

    Friend Function ReadTextAfterId(p As Byte()) As String
        If p Is Nothing OrElse p.Length <= 5 Then Return ""
        Return Encoding.UTF8.GetString(p, 5, p.Length - 5)
    End Function

    Friend Function ParseOffer(p As Byte(), ByRef id As Integer, ByRef entries As List(Of DragEntry), ByRef total As Long) As String
        id = 0 : entries = New List(Of DragEntry)() : total = 0
        If p Is Nothing OrElse p.Length < 17 Then Return "حزمة OFFER غير صالحة"
        id = BitConverter.ToInt32(p, 1)
        Dim count = BitConverter.ToInt32(p, 5)
        total = BitConverter.ToInt64(p, 9)
        If count < 0 OrElse count > 10000 Then Return "عدد عناصر غير صالح"
        If total < 0 Then Return "حجم غير صالح"
        Dim pos = 17
        For i = 1 To count
            If pos + 22 > p.Length Then Return "حزمة OFFER مقطوعة"
            Dim n = CInt(BitConverter.ToInt16(p, pos))
            pos += 2
            If n < 0 OrElse n > 8192 OrElse pos + n + 17 > p.Length Then Return "مسار غير صالح"
            Dim rel = Encoding.UTF8.GetString(p, pos, n)
            pos += n
            Dim size = BitConverter.ToInt64(p, pos)
            Dim isDir = (p(pos + 8) <> 0)
            Dim mtime = BitConverter.ToInt64(p, pos + 9)
            pos += 17
            If size < 0 Then Return "حجم عنصر غير صالح"
            entries.Add(New DragEntry With {.RelPath = rel, .Size = size, .IsDir = isDir, .MTime = mtime})
        Next
        Return Nothing
    End Function

    Private Sub WriteI16(ms As MemoryStream, v As Short)
        Dim b = BitConverter.GetBytes(v)
        ms.Write(b, 0, 2)
    End Sub

    Private Sub WriteI32(ms As MemoryStream, v As Integer)
        Dim b = BitConverter.GetBytes(v)
        ms.Write(b, 0, 4)
    End Sub

    Private Sub WriteI64(ms As MemoryStream, v As Long)
        Dim b = BitConverter.GetBytes(v)
        ms.Write(b, 0, 8)
    End Sub
End Module

''' <summary>حماية المسارات: لا كتابة خارج مجلد التخزين المؤقت أبداً.</summary>
Friend Module DragPathGuard
    Friend Function TryResolve(rootFull As String, rel As String, ByRef full As String, ByRef reason As String) As Boolean
        full = "" : reason = ""
        If String.IsNullOrWhiteSpace(rel) Then
            reason = "مسار فارغ"
            Return False
        End If
        If Path.IsPathRooted(rel) OrElse rel.Contains(":") OrElse rel.Contains("..") Then
            reason = "مسار غير مسموح"
            Return False
        End If
        Dim parts = rel.Replace("/"c, "\"c).Split(New Char() {"\"c}, StringSplitOptions.None)
        If parts.Length = 0 OrElse parts.Length > 64 Then
            reason = "مسار غير صالح"
            Return False
        End If
        For Each part In parts
            If part = "" OrElse part = "." OrElse part = ".." Then
                reason = "مسار غير صالح"
                Return False
            End If
            If part.Length > 180 Then
                reason = "اسم طويل جداً"
                Return False
            End If
            For Each bad In Path.GetInvalidFileNameChars()
                If part.IndexOf(bad) >= 0 Then
                    reason = "اسم غير صالح"
                    Return False
                End If
            Next
            Dim up = part.ToUpperInvariant()
            If up = "CON" OrElse up = "PRN" OrElse up = "AUX" OrElse up = "NUL" Then
                reason = "اسم محجوز"
                Return False
            End If
            If (up.StartsWith("COM") OrElse up.StartsWith("LPT")) AndAlso up.Length = 4 AndAlso up(3) >= "1"c AndAlso up(3) <= "9"c Then
                reason = "اسم محجوز"
                Return False
            End If
        Next
        Try
            Dim candidate = Path.GetFullPath(Path.Combine(rootFull, String.Join("\", parts)))
            Dim prefix = rootFull.TrimEnd("\"c) & "\"c
            If Not candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) Then
                reason = "المسار خارج مجلد الاستلام"
                Return False
            End If
            full = candidate
            Return True
        Catch ex As Exception
            reason = ex.Message
            Return False
        End Try
    End Function
End Module

''' <summary>ملفات sparse على NTFS: تسمح بنقل ملفات كبيرة دون حجز مساحة فعلية للبيانات الصفرية.</summary>
Friend Module SparseUtil
    <DllImport("kernel32.dll", SetLastError:=True)>
    Private Function DeviceIoControl(hDevice As IntPtr, code As Integer, inBuf As IntPtr, inSize As Integer,
                                     outBuf As IntPtr, outSize As Integer, ByRef returned As Integer,
                                     overlapped As IntPtr) As Boolean
    End Function

    Friend Sub MakeSparse(fs As FileStream)
        Dim returned As Integer = 0
        If Not DeviceIoControl(fs.SafeFileHandle.DangerousGetHandle(), &H900C4, IntPtr.Zero, 0,
                               IntPtr.Zero, 0, returned, IntPtr.Zero) Then
            Throw New IOException("تعذر إنشاء ملف sparse: " & Marshal.GetLastWin32Error())
        End If
    End Sub

    Friend Function IsAllZero(buf As Byte(), offset As Integer, count As Integer) As Boolean
        For i = offset To offset + count - 1
            If buf(i) <> 0 Then Return False
        Next
        Return True
    End Function
End Module

''' <summary>مرسل قناة البيانات: يبث الملف مباشرة من القرص إلى الشبكة على خيط مستقل.</summary>
Friend NotInheritable Class DragTransferClient
    Public Event Progress(fileName As String, done As Long, total As Long)
    Public Event Completed()
    Public Event Failed(reason As String)

    Private canceled As Integer
    Private activeChannel As SecureChannel

    Public Sub Cancel()
        Interlocked.Exchange(canceled, 1)
        Dim ch = activeChannel
        If ch IsNot Nothing AndAlso ch.Alive Then
            Try
                ch.Send(DragProtocol.SimpleFrame(DragWire.Cancel, 0))
            Catch ex As Exception
                Debug.WriteLine(ex.Message)
            End Try
        End If
    End Sub

    Public Function Send(ip As String, port As Integer, baseKey As Byte(), entries As List(Of DragEntry), transferId As Integer) As Boolean
        Dim client As TcpClient = Nothing
        Dim ch As SecureChannel = Nothing
        Dim total As Long = 0
        For Each e In entries
            If Not e.IsDir Then total += e.Size
        Next
        Try
            If IsCanceled() Then Return False
            client = New TcpClient()
            client.NoDelay = True
            client.SendBufferSize = 1048576
            client.ReceiveBufferSize = 1048576
            Dim ar = client.BeginConnect(ip, port, Nothing, Nothing)
            If Not ar.AsyncWaitHandle.WaitOne(10000) Then Throw New IOException("تعذر الاتصال بقناة البيانات (انتهت المهلة)")
            client.EndConnect(ar)
            ch = SecureChannel.ClientHandshake(client, baseKey, DragWire.IdleTimeoutMs)
            activeChannel = ch
            ch.Send(DragProtocol.OfferFrame(transferId, entries, total))
            Dim answer = ch.Receive()
            If answer Is Nothing OrElse answer.Length = 0 Then Throw New IOException("انقطعت قناة البيانات")
            If answer(0) = DragWire.ErrMsg Then
                RaiseEvent Failed(DragProtocol.ReadTextAfterId(answer))
                Return False
            End If
            If answer(0) <> DragWire.Accept Then
                RaiseEvent Failed("رفض الجهاز الآخر الاستلام")
                Return False
            End If

            Dim overallDone As Long = 0
            For i = 0 To entries.Count - 1
                Dim e = entries(i)
                If e.IsDir Then Continue For
                If Not SendOne(ch, transferId, i, e, total, overallDone) Then Return False
            Next
            ch.Send(DragProtocol.SimpleFrame(DragWire.AllDone, transferId))
            RaiseEvent Completed()
            Return True
        Catch ex As AuthException
            RaiseEvent Failed(ex.Message)
            Return False
        Catch ex As Exception
            RaiseEvent Failed(ex.Message)
            Return False
        Finally
            activeChannel = Nothing
            If ch IsNot Nothing Then ch.Close()
            If client IsNot Nothing Then
                Try
                    client.Close()
                Catch ex As Exception
                    Debug.WriteLine(ex.Message)
                End Try
            End If
        End Try
    End Function

    Private Function IsCanceled() As Boolean
        Return Interlocked.CompareExchange(canceled, 0, 0) <> 0
    End Function

    Private Function SendOne(ch As SecureChannel, id As Integer, index As Integer, e As DragEntry,
                             total As Long, ByRef overallDone As Long) As Boolean
        If Not File.Exists(e.SourcePath) Then
            RaiseEvent Failed("الملف غير موجود: " & e.RelPath)
            Return False
        End If
        Dim fs As FileStream = Nothing
        Dim sha As HashAlgorithm = Nothing
        Try
            fs = New FileStream(e.SourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                                DragWire.ChunkSize, FileOptions.SequentialScan)
            sha = SHA256.Create()
            Dim buf(DragWire.ChunkSize - 1) As Byte
            Dim offset As Long = 0
            Dim unacked As Long = 0
            Dim lastAck As Long = 0
            RaiseEvent Progress(e.RelPath, overallDone, total)
            Do
                If IsCanceled() Then
                    RaiseEvent Failed("أُلغي النقل")
                    Return False
                End If
                Dim n = fs.Read(buf, 0, buf.Length)
                If n <= 0 Then Exit Do
                sha.TransformBlock(buf, 0, n, buf, 0)
                ch.Send(DragProtocol.ChunkFrame(id, index, offset, buf, n))
                offset += n
                unacked += n
                overallDone += n
                RaiseEvent Progress(e.RelPath, Math.Min(overallDone, total), total)
                If unacked >= DragWire.WindowSize Then
                    If Not WaitAck(ch, id, index, lastAck, unacked) Then Return False
                End If
            Loop
            If offset <> e.Size Then
                RaiseEvent Failed("تغيّر الملف أثناء النقل: " & e.RelPath)
                Return False
            End If
            sha.TransformFinalBlock(New Byte() {}, 0, 0)
            ch.Send(DragProtocol.FileEndFrame(id, index, sha.Hash))
            ' FILE_DONE يعني أن المستقبل استلم كل الشرائح وتحقق منها؛ أي ACK متبقٍ يُتجاهل.
            Dim doneReply As Byte() = Nothing
            Do
                doneReply = ch.Receive()
                If doneReply Is Nothing OrElse doneReply.Length = 0 Then Throw New IOException("انقطعت قناة البيانات")
                If doneReply(0) = DragWire.Ack Then Continue Do
                If doneReply(0) = DragWire.ErrMsg Then
                    RaiseEvent Failed(DragProtocol.ReadTextAfterId(doneReply))
                    Return False
                End If
                If doneReply(0) = DragWire.FileDone Then Exit Do
                Throw New IOException("رسالة غير متوقعة في قناة البيانات")
            Loop
            Return True
        Catch ex As Exception
            RaiseEvent Failed(ex.Message)
            Return False
        Finally
            If sha IsNot Nothing Then sha.Dispose()
            If fs IsNot Nothing Then fs.Dispose()
        End Try
    End Function

    Private Function WaitAck(ch As SecureChannel, id As Integer, index As Integer, ByRef lastAck As Long, ByRef unacked As Long) As Boolean
        While unacked > 0
            Dim p = ch.Receive()
            If p Is Nothing OrElse p.Length = 0 Then Throw New IOException("انقطعت قناة البيانات")
            Select Case p(0)
                Case DragWire.Ack
                    If p.Length >= 17 Then
                        Dim ack = BitConverter.ToInt64(p, 9)
                        If ack > lastAck Then
                            unacked = Math.Max(0, unacked - (ack - lastAck))
                            lastAck = ack
                        End If
                    End If
                Case DragWire.ErrMsg
                    RaiseEvent Failed(DragProtocol.ReadTextAfterId(p))
                    Return False
                Case Else
                    Throw New IOException("رسالة غير متوقعة في قناة البيانات")
            End Select
            If IsCanceled() Then
                RaiseEvent Failed("أُلغي النقل")
                Return False
            End If
        End While
        Return True
    End Function
End Class

''' <summary>مستقبل قناة البيانات: يكتب العناصر في مجلد مؤقت ويحقق من كل ملف.</summary>
Friend NotInheritable Class DragTransferServer
    Implements IDisposable

    Public Event Progress(fileName As String, done As Long, total As Long)
    Public Event Completed(stagingDirectory As String)
    Public Event Failed(reason As String)

    Private NotInheritable Class PendingFile
        Public Index As Integer
        Public Rel As String
        Public Size As Long
        Public FinalPath As String
        Public TempPath As String
        Public Fs As FileStream
        Public Sha As HashAlgorithm
        Public Done As Long
        Public LastAck As Long
    End Class

    Private ReadOnly port As Integer
    Private ReadOnly baseKey As Byte()
    Private ReadOnly stagingRoot As String
    Private listener As TcpListener
    Private running As Boolean
    Private acceptThread As Thread
    Private activeChannel As SecureChannel
    Private disposedValue As Boolean

    Public Sub New(dataPort As Integer, key As Byte(), root As String)
        port = dataPort
        baseKey = key
        stagingRoot = root
    End Sub

    Public Sub Start()
        If running Then Return
        Try
            listener = New TcpListener(IPAddress.Any, port)
            listener.Start()
            running = True
            acceptThread = New Thread(AddressOf AcceptLoop)
            acceptThread.IsBackground = True
            acceptThread.Name = "SM-DragData"
            acceptThread.Priority = ThreadPriority.BelowNormal
            acceptThread.Start()
        Catch ex As Exception
            RaiseEvent Failed("تعذر فتح قناة البيانات على المنفذ " & port & ": " & ex.Message)
        End Try
    End Sub

    Public Sub StopAll()
        running = False
        Try
            If listener IsNot Nothing Then listener.Stop()
        Catch ex As Exception
            Debug.WriteLine(ex.Message)
        End Try
        listener = Nothing
        Dim ch = activeChannel
        If ch IsNot Nothing Then ch.Close()
    End Sub

    Private Sub AcceptLoop()
        While running
            Try
                Dim c = listener.AcceptTcpClient()
                c.NoDelay = True
                c.SendBufferSize = 1048576
                c.ReceiveBufferSize = 1048576
                HandleClient(c)
            Catch ex As Exception
                If running Then Debug.WriteLine("DragData accept: " & ex.Message)
                If Not running Then Exit While
                Thread.Sleep(100)
            End Try
        End While
    End Sub

    Private Sub HandleClient(c As TcpClient)
        Dim ch As SecureChannel = Nothing
        Dim files As New Dictionary(Of Integer, PendingFile)()
        Dim staging As String = Nothing
        Dim id As Integer = 0
        Dim total As Long = 0
        Try
            ch = SecureChannel.ServerHandshake(c, baseKey, DragWire.IdleTimeoutMs)
            activeChannel = ch
            Dim offer = ch.Receive()
            Dim entries As List(Of DragEntry) = Nothing
            Dim reason = DragProtocol.ParseOffer(offer, id, entries, total)
            If reason IsNot Nothing Then
                SafeSend(ch, DragProtocol.ErrorFrame(id, reason))
                Exit Sub
            End If

            staging = Path.Combine(stagingRoot, "drop-" & id.ToString() & "-" & Guid.NewGuid().ToString("N").Substring(0, 8))
            Directory.CreateDirectory(staging)
            Dim rootFull = Path.GetFullPath(staging)

            Dim sumSize As Long = 0
            For Each e In entries
                If Not e.IsDir Then sumSize += e.Size
            Next
            If sumSize <> total Then
                SafeSend(ch, DragProtocol.ErrorFrame(id, "مجموع الأحجام لا يطابق الإعلان"))
                Cleanup(staging)
                Exit Sub
            End If
            ' الملفات تُنشأ sparse، لذلك لا نحجز المساحة الكاملة مقدماً؛
            ' فشل الكتابة الفعلي سيظهر كخطأ واضح أثناء الاستلام.
            Dim drv As New DriveInfo(Path.GetPathRoot(rootFull))
            If drv.IsReady AndAlso drv.AvailableFreeSpace < 33554432 Then
                SafeSend(ch, DragProtocol.ErrorFrame(id, "لا توجد مساحة كافية"))
                Cleanup(staging)
                Exit Sub
            End If

            For i = 0 To entries.Count - 1
                Dim e = entries(i)
                Dim full As String = ""
                Dim bad As String = ""
                If Not DragPathGuard.TryResolve(rootFull, e.RelPath, full, bad) Then
                    SafeSend(ch, DragProtocol.ErrorFrame(id, "مسار مرفوض: " & bad))
                    Cleanup(staging)
                    Exit Sub
                End If
                If e.IsDir Then
                    Directory.CreateDirectory(full)
                Else
                    Dim parent = Path.GetDirectoryName(full)
                    If Not String.IsNullOrEmpty(parent) Then Directory.CreateDirectory(parent)
                    Dim pf As New PendingFile With {
                        .Index = i, .Rel = e.RelPath, .Size = e.Size, .FinalPath = full,
                        .TempPath = full & ".part-" & Guid.NewGuid().ToString("N").Substring(0, 6)}
                    pf.Fs = New FileStream(pf.TempPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                                           DragWire.ChunkSize, FileOptions.RandomAccess)
                    SparseUtil.MakeSparse(pf.Fs)
                    pf.Fs.SetLength(e.Size)
                    pf.Sha = SHA256.Create()
                    files(i) = pf
                End If
            Next
            SafeSend(ch, DragProtocol.AcceptFrame(id))
            RaiseEvent Progress("", 0, total)

            Dim overallDone As Long = 0
            While True
                Dim p = ch.Receive()
                If p Is Nothing OrElse p.Length = 0 Then Throw New IOException("انقطعت قناة البيانات")
                Select Case p(0)
                    Case DragWire.Chunk
                        If p.Length < 21 Then Throw New IOException("شريحة غير صالحة")
                        Dim idx = BitConverter.ToInt32(p, 5)
                        Dim off = BitConverter.ToInt64(p, 9)
                        Dim cnt = BitConverter.ToInt32(p, 17)
                        If cnt <= 0 OrElse p.Length < 21 + cnt Then Throw New IOException("شريحة مقطوعة")
                        Dim pf As PendingFile = Nothing
                        If Not files.TryGetValue(idx, pf) Then Throw New IOException("شريحة لملف غير معلوم")
                        If off <> pf.Done Then Throw New IOException("ترتيب الشرائح غير صحيح")
                        If pf.Done + cnt > pf.Size Then Throw New IOException("بيانات أكثر من الحجم المعلن")
                        pf.Fs.Position = off
                        If Not SparseUtil.IsAllZero(p, 21, cnt) Then pf.Fs.Write(p, 21, cnt)
                        pf.Sha.TransformBlock(p, 21, cnt, p, 21)
                        pf.Done += cnt
                        overallDone += cnt
                        If pf.Done - pf.LastAck >= DragWire.AckStep Then
                            pf.LastAck = pf.Done
                            SafeSend(ch, DragProtocol.AckFrame(id, idx, pf.Done))
                        End If
                        RaiseEvent Progress(pf.Rel, Math.Min(overallDone, total), total)

                    Case DragWire.FileEnd
                        If p.Length < 41 Then Throw New IOException("نهاية ملف غير صالحة")
                        Dim idx = BitConverter.ToInt32(p, 5)
                        Dim pf As PendingFile = Nothing
                        If Not files.TryGetValue(idx, pf) Then Throw New IOException("ملف غير معلوم")
                        If pf.Done <> pf.Size Then Throw New IOException("حجم الملف لا يطابق المعلن")
                        pf.Sha.TransformFinalBlock(New Byte() {}, 0, 0)
                        Dim hash = New Byte(31) {}
                        Buffer.BlockCopy(p, 9, hash, 0, 32)
                        If Not Crypto.ConstEq(pf.Sha.Hash, hash, 32) Then Throw New IOException("فشل التحقق من SHA-256: " & pf.Rel &
                            " actual=" & BitConverter.ToString(pf.Sha.Hash).Replace("-", "") &
                            " expected=" & BitConverter.ToString(hash).Replace("-", ""))
                        pf.Fs.Flush()
                        pf.Fs.Dispose()
                        pf.Fs = Nothing
                        pf.Sha.Dispose()
                        pf.Sha = Nothing
                        If File.Exists(pf.FinalPath) Then File.Delete(pf.FinalPath)
                        File.Move(pf.TempPath, pf.FinalPath)
                        pf.TempPath = Nothing
                        SafeSend(ch, DragProtocol.DoneFrame(id, idx))

                    Case DragWire.AllDone
                        RaiseEvent Progress("", total, total)
                        DragLog.Write("Receive completed staging=" & staging)
                        RaiseEvent Completed(staging)
                        Exit While

                    Case DragWire.Cancel
                        Cleanup(staging)
                        staging = Nothing
                        RaiseEvent Failed("ألغى المرسل النقل")
                        Exit While

                    Case DragWire.ErrMsg
                        Cleanup(staging)
                        staging = Nothing
                        RaiseEvent Failed(DragProtocol.ReadTextAfterId(p))
                        Exit While

                    Case Else
                        Throw New IOException("رسالة غير متوقعة في قناة البيانات")
                End Select
            End While
        Catch ex As AuthException
            SafeSend(ch, DragProtocol.ErrorFrame(id, ex.Message))
            If staging IsNot Nothing Then Cleanup(staging)
            RaiseEvent Failed(ex.Message)
        Catch ex As Exception
            If staging IsNot Nothing Then Cleanup(staging)
            RaiseEvent Failed(ex.Message)
        Finally
            For Each kv In files
                Dim pf = kv.Value
                Try
                    If pf.Fs IsNot Nothing Then pf.Fs.Dispose()
                Catch ex As Exception
                    Debug.WriteLine(ex.Message)
                End Try
                Try
                    If pf.Sha IsNot Nothing Then pf.Sha.Dispose()
                Catch ex As Exception
                    Debug.WriteLine(ex.Message)
                End Try
                If pf.TempPath IsNot Nothing Then
                    Try
                        If File.Exists(pf.TempPath) Then File.Delete(pf.TempPath)
                    Catch ex As Exception
                        Debug.WriteLine(ex.Message)
                    End Try
                End If
            Next
            activeChannel = Nothing
            If ch IsNot Nothing Then ch.Close()
            Try
                c.Close()
            Catch ex As Exception
                Debug.WriteLine(ex.Message)
            End Try
        End Try
    End Sub

    Private Shared Sub SafeSend(ch As SecureChannel, frame As Byte())
        If ch Is Nothing OrElse Not ch.Alive Then Return
        Try
            ch.Send(frame)
        Catch ex As Exception
            Debug.WriteLine(ex.Message)
        End Try
    End Sub

    Private Shared Sub Cleanup(dir As String)
        If String.IsNullOrEmpty(dir) Then Return
        Try
            If Directory.Exists(dir) Then Directory.Delete(dir, True)
        Catch ex As Exception
            Debug.WriteLine(ex.Message)
        End Try
    End Sub

    Public Sub Dispose() Implements IDisposable.Dispose
        If disposedValue Then Return
        disposedValue = True
        StopAll()
    End Sub
End Class

''' <summary>اختبار ذاتي مدمج: لا ينشئ مجلد tests داخل المشروع المنشور.</summary>
Friend Module DragSelfTest
    Friend Const ResultPath As String = "C:\Users\benharrat\AppData\Local\Temp\sm-drag-selftest-result.txt"

    Private Sub Report(line As String)
        Try
            File.WriteAllText(ResultPath, line & Environment.NewLine, Encoding.UTF8)
        Catch ex As Exception
            Debug.WriteLine(ex.Message)
        End Try
        Console.WriteLine(line)
    End Sub

    Friend Function Run(full As Boolean) As Boolean
        ' انحدار: تأكيد أن إطار DRAG_BEGIN يحتوي 20 بايت وأن قراءته صحيحة.
        Dim ctrl = Wire.DragBegin(7, 2, 12345678901L, ScreenSide.Right, 0.4321)
        If ctrl.Length <> 20 OrElse Wire.DragId(ctrl) <> 7 OrElse Wire.DragCount(ctrl) <> 2 OrElse _
           Wire.DragTotal(ctrl) <> 12345678901L OrElse Wire.DragSide(ctrl) <> ScreenSide.Right OrElse _
           Math.Abs(Wire.DragRatio(ctrl) - 0.4321) > 0.00011 Then
            Report("SELFTEST_FAIL: invalid DRAG_BEGIN frame")
            Return False
        End If

        Dim root = Path.Combine(Path.GetTempPath(), "sm-drag-selftest-" & Guid.NewGuid().ToString("N").Substring(0, 8))
        Dim staging = Path.Combine(root, "staging")
        Dim source = Path.Combine(root, "source")
        Directory.CreateDirectory(staging)
        Directory.CreateDirectory(source)
        Dim key = Crypto.DeriveKey("SELF-TEST-KEY-2026")
        Dim port = 12311
        Dim server As New DragTransferServer(port, key, staging)
        Dim failed As String = Nothing
        Dim completedDir As String = Nothing
        AddHandler server.Completed, Sub(d As String) completedDir = d
        AddHandler server.Failed, Sub(r As String) failed = r
        server.Start()
        Try
            Dim oneKb = Path.Combine(source, "one.bin")
            File.WriteAllBytes(oneKb, New Byte(1023) {})
            Dim arabicDir = Path.Combine(source, "مجلد_عربي")
            Directory.CreateDirectory(arabicDir)
            File.WriteAllText(Path.Combine(arabicDir, "ملف.txt"), "مرحبا ShareMouse")

            Dim bigPath = Path.Combine(source, If(full, "big.bin", "medium.bin"))
            Dim bigSize As Long = If(full, 2147483648L, 16777216L)
            Using fs = New FileStream(bigPath, FileMode.Create, FileAccess.Write)
                If full Then SparseUtil.MakeSparse(fs)
                fs.SetLength(bigSize)
            End Using

            Dim entries As New List(Of DragEntry)()
            entries.Add(New DragEntry With {.RelPath = "one.bin", .Size = 1024, .SourcePath = oneKb})
            entries.Add(New DragEntry With {.RelPath = "مجلد_عربي\ملف.txt", .Size = New FileInfo(Path.Combine(arabicDir, "ملف.txt")).Length, .SourcePath = Path.Combine(arabicDir, "ملف.txt")})
            entries.Add(New DragEntry With {.RelPath = If(full, "big.bin", "medium.bin"), .Size = bigSize, .SourcePath = bigPath})

            Dim sw = Stopwatch.StartNew()
            Dim client As New DragTransferClient()
            Dim clientErr As String = Nothing
            AddHandler client.Failed, Sub(r As String) clientErr = r
            Dim ok = client.Send("127.0.0.1", port, key, entries, 1)
            sw.Stop()
            If Not ok Then
                Report("SELFTEST_FAIL: " & clientErr)
                Return False
            End If
            If failed IsNot Nothing Then
                Report("SELFTEST_FAIL(server): " & failed)
                Return False
            End If
            Thread.Sleep(300)
            If completedDir Is Nothing Then
                Report("SELFTEST_FAIL: لم يكتمل الاستلام")
                Return False
            End If
            Dim okAll = True
            For Each rel In New String() {"one.bin", "مجلد_عربي\ملف.txt", If(full, "big.bin", "medium.bin")}
                If Not File.Exists(Path.Combine(completedDir, rel)) Then
                    Report("SELFTEST_FAIL: مفقود " & rel)
                    okAll = False
                End If
            Next
            If Not okAll Then Return False

            ' حالة حدّية: مسار خبيث يجب أن يُرفض
            Dim evil As New List(Of DragEntry)()
            evil.Add(New DragEntry With {.RelPath = "..\\..\\x.txt", .Size = 3, .SourcePath = oneKb})
            Dim evilClient As New DragTransferClient()
            Dim evilErr As String = Nothing
            AddHandler evilClient.Failed, Sub(r As String) evilErr = r
            If evilClient.Send("127.0.0.1", port, key, evil, 2) Then
                Report("SELFTEST_FAIL: قُبل مسار خبيث")
                Return False
            End If
            If evilErr Is Nothing Then
                Report("SELFTEST_FAIL: لم يُبلَّغ عن رفض المسار الخبيث")
                Return False
            End If
            Dim mb = bigSize / 1048576.0
            Report("SELFTEST_PASS: " & mb.ToString("0") & " MB in " & sw.Elapsed.TotalSeconds.ToString("0.00") & " s (" &
                              (mb / Math.Max(0.01, sw.Elapsed.TotalSeconds)).ToString("0.0") & " MB/s), paths validated")
            Return True
        Catch ex As Exception
            Report("SELFTEST_FAIL: " & ex.Message)
            Return False
        Finally
            server.StopAll()
            server.Dispose()
            Try
                Directory.Delete(root, True)
            Catch ex As Exception
                Debug.WriteLine(ex.Message)
            End Try
        End Try
    End Function
End Module
