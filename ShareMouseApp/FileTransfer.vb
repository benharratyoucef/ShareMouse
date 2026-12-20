Option Strict On
Option Explicit On

Imports System.Collections.Concurrent
Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.IO
Imports System.Security.Cryptography
Imports System.Threading

''' <summary>دوال مساعدة لأسماء الملفات وحفظها بأمان داخل مجلد محدد فقط.</summary>
Friend Module FileUtil

    ''' <summary>ينظّف الاسم القادم من الشبكة: يزيل أي مسار ويحذف الرموز غير الصالحة.</summary>
    Friend Function SanitizeFileName(raw As String) As String
        If String.IsNullOrWhiteSpace(raw) Then Return "ملف"
        Dim name = raw.Replace("/"c, "\"c)
        Try
            name = Path.GetFileName(name)
        Catch ex As Exception
            Debug.WriteLine(ex.Message)
            name = raw
        End Try
        For Each c In Path.GetInvalidFileNameChars()
            name = name.Replace(c, "_"c)
        Next
        name = name.Replace("/"c, "_"c).Replace("\"c, "_"c).Trim().TrimEnd("."c)
        If name = "" OrElse name = "." OrElse name = ".." Then name = "ملف"
        If name.Length > 150 Then
            Dim ext = Path.GetExtension(name)
            If ext.Length > 20 Then ext = ""
            name = name.Substring(0, 150 - ext.Length) & ext
        End If
        Return name
    End Function

    ''' <summary>يعيد مساراً فريداً داخل المجلد: file.txt ثم file (1).txt ...</summary>
    Friend Function UniquePath(dir As String, fileName As String) As String
        Dim candidate = Path.Combine(dir, fileName)
        If Not File.Exists(candidate) Then Return candidate
        Dim baseName = Path.GetFileNameWithoutExtension(fileName)
        Dim ext = Path.GetExtension(fileName)
        For i = 1 To 9999
            candidate = Path.Combine(dir, baseName & " (" & i.ToString() & ")" & ext)
            If Not File.Exists(candidate) Then Return candidate
        Next
        Return Path.Combine(dir, baseName & " (" & Guid.NewGuid().ToString("N").Substring(0, 8) & ")" & ext)
    End Function
End Module

''' <summary>يستقبل شرائح الملف ويكتبها في مجلد تشغيل البرنامج ثم يتحقق من سلامتها.</summary>
Friend NotInheritable Class FileReceiver
    Implements IDisposable

    Public Event Progress(fileName As String, done As Long, total As Long)
    Public Event Completed(fileName As String, savedPath As String)
    Public Event Failed(fileName As String, reason As String)

    Private NotInheritable Class Incoming
        Public Id As Integer
        Public Name As String
        Public Total As Long
        Public Done As Long
        Public FinalPath As String
        Public TempPath As String
        Public Fs As FileStream
        Public Sha As HashAlgorithm
        Public LastProgressTick As Integer
    End Class

    Private ReadOnly saveDir As String
    Private ReadOnly sync As New Object()
    Private cur As Incoming
    Private disposed As Boolean

    ' التحكم في التدفق (Backpressure) للملفات الكبيرة:
    Private Const AckThreshold As Long = 262144   ' 256 KB — يرسل المستقبل تأكيداً كل هذا المقدار كتبه على القرص
    Private Const WindowSize As Long = 524288     ' 512 KB — المرسل لا يتعدى هذا المقدار دون انتظار تأكيد
    Private lastAckSent As Long                   ' آخر بايت تم إرسال تأكيد له للمستقبل

    Public Sub New(saveDir As String)
        Me.saveDir = saveDir
    End Sub

    Public ReadOnly Property SaveDirectory As String
        Get
            Return saveDir
        End Get
    End Property

    ''' <summary>يعالج رسالة ملف قادمة. reply يُستخدم لإرسال رد (مثل رسالة خطأ) للطرف الآخر.</summary>
    Public Sub Process(p As Byte(), reply As Action(Of Byte()))
        If p Is Nothing OrElse p.Length = 0 Then Return
        Select Case p(0)
            Case Wire.T_FILE_START
                HandleStart(p, reply)
            Case Wire.T_FILE_DATA
                HandleData(p, reply)
            Case Wire.T_FILE_END
                HandleEnd(p, reply)
            Case Wire.T_FILE_ERR
                HandlePeerError(p)
        End Select
    End Sub

    Private Sub HandleStart(p As Byte(), reply As Action(Of Byte()))
        If p.Length < 13 Then Return
        Dim id = BitConverter.ToInt32(p, 1)
        Dim total = BitConverter.ToInt64(p, 5)
        Dim rawName = Wire.ReadFileName(p)
        Dim safeName = FileUtil.SanitizeFileName(rawName)
        lastAckSent = 0

        Dim err As String = Nothing
        If total < 0 Then
            err = "حجم الملف غير صالح"
        Else
            Try
                If Not Directory.Exists(saveDir) Then Directory.CreateDirectory(saveDir)
            Catch ex As Exception
                err = "تعذر الوصول إلى مجلد البرنامج: " & ex.Message
            End Try
        End If
        If err Is Nothing Then
            Try
                Dim root = Path.GetPathRoot(saveDir)
                If Not String.IsNullOrEmpty(root) Then
                    Dim drv As New DriveInfo(root)
                    If drv.IsReady AndAlso drv.AvailableFreeSpace < total Then
                        err = "لا توجد مساحة كافية على الجهاز المستقبِل"
                    End If
                End If
            Catch ex As Exception
                ' تعذّر قراءة معلومات القرص (مثلاً مسار شبكة)؛ نكمل وسيظهر أي خطأ كتابة لاحقاً
                Debug.WriteLine(ex.Message)
            End Try
        End If

        If err IsNot Nothing Then
            SafeReply(reply, Wire.FileError(id, 1, err))
            RaiseEvent Failed(safeName, err)
            Return
        End If

        Dim rejectMsg As String = Nothing
        Dim openErr As String = Nothing
        SyncLock sync
            If disposed Then
                rejectMsg = "الاستقبال متوقف"
            ElseIf cur IsNot Nothing Then
                rejectMsg = "يوجد ملف آخر قيد الاستقبال"
            Else
                Try
                    Dim finalPath = FileUtil.UniquePath(saveDir, safeName)
                    Dim tempPath = Path.Combine(saveDir, ".sm-" & Guid.NewGuid().ToString("N") & ".part")
                    Dim fs As New FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                                             Wire.FileChunkSize, FileOptions.SequentialScan)
                    Dim sha = SHA256.Create()
                    cur = New Incoming With {
                        .Id = id, .Name = safeName, .Total = total,
                        .FinalPath = finalPath, .TempPath = tempPath, .Fs = fs, .Sha = sha,
                        .LastProgressTick = Environment.TickCount
                    }
                Catch ex As Exception
                    openErr = "تعذر إنشاء الملف: " & ex.Message
                End Try
            End If
        End SyncLock

        If rejectMsg IsNot Nothing Then
            SafeReply(reply, Wire.FileError(id, 2, rejectMsg))
            RaiseEvent Failed(safeName, rejectMsg)
            Return
        End If
        If openErr IsNot Nothing Then
            SafeReply(reply, Wire.FileError(id, 3, openErr))
            RaiseEvent Failed(safeName, openErr)
            Return
        End If
        RaiseEvent Progress(safeName, 0, total)
    End Sub

    Private Sub HandleData(p As Byte(), reply As Action(Of Byte()))
        If p.Length < 5 Then Return
        Dim id = BitConverter.ToInt32(p, 1)
        Dim count = p.Length - 5
        If count <= 0 Then Return

        Dim name As String = Nothing
        Dim done As Long = 0
        Dim total As Long = 0
        Dim failMsg As String = Nothing
        Dim failedId As Integer = 0
        Dim notify As Boolean = False

        SyncLock sync
            If cur Is Nothing OrElse cur.Id <> id Then Return
            If cur.Done + count > cur.Total Then
                failMsg = "بيانات أكثر من الحجم المعلن"
                failedId = cur.Id
                name = cur.Name
                AbortCurrentLocked()
            Else
                Try
                    cur.Fs.Write(p, 5, count)
                    cur.Sha.TransformBlock(p, 5, count, p, 5)
                    cur.Done += count
                    name = cur.Name
                    done = cur.Done
                    total = cur.Total
                    Dim now = Environment.TickCount
                    If now - cur.LastProgressTick >= 100 OrElse cur.Done >= cur.Total Then
                        cur.LastProgressTick = now
                        notify = True
                    End If
                    ' إرسال تأكيد استلام للمرسل كل AckerThreshold بايت (يسمح بالتحكم في التدفق)
                    If cur.Done - lastAckSent >= AckThreshold Then
                        lastAckSent = cur.Done
                        SafeReply(reply, Wire.FileAck(id, cur.Done))
                    End If
                Catch ex As Exception
                    failMsg = "فشل الكتابة على القرص: " & ex.Message
                    failedId = cur.Id
                    name = cur.Name
                    AbortCurrentLocked()
                End Try
            End If
        End SyncLock

        If failMsg IsNot Nothing Then
            SafeReply(reply, Wire.FileError(failedId, 4, failMsg))
            RaiseEvent Failed(name, failMsg)
            Return
        End If
        If notify Then RaiseEvent Progress(name, done, total)
    End Sub

    Private Sub HandleEnd(p As Byte(), reply As Action(Of Byte()))
        If p.Length < 37 Then Return
        Dim hash = Wire.ReadFileHash(p)
        If hash Is Nothing Then Return
        Dim id = BitConverter.ToInt32(p, 1)
        Dim inc As Incoming = Nothing
        SyncLock sync
            If cur Is Nothing OrElse cur.Id <> id Then Return
            inc = cur
            cur = Nothing
        End SyncLock

        Dim err As String = Nothing
        Dim finalPath As String = Nothing
        Try
            inc.Sha.TransformFinalBlock(New Byte() {}, 0, 0)
            Dim actual = inc.Sha.Hash
            inc.Fs.Flush()
            inc.Fs.Dispose()
            inc.Fs = Nothing
            inc.Sha.Dispose()
            inc.Sha = Nothing

            If inc.Done <> inc.Total Then
                err = "حجم الملف المستلم لا يطابق المعلن"
            ElseIf actual Is Nothing OrElse Not Crypto.ConstEq(actual, hash, 32) Then
                err = "فشل التحقق من سلامة الملف (SHA-256)"
            Else
                finalPath = FileUtil.UniquePath(saveDir, inc.Name)
                File.Move(inc.TempPath, finalPath)
            End If
        Catch ex As Exception
            err = "تعذر حفظ الملف: " & ex.Message
        Finally
            Try
                If inc.Fs IsNot Nothing Then inc.Fs.Dispose()
            Catch ex As Exception
                Debug.WriteLine(ex.Message)
            End Try
            Try
                If inc.Sha IsNot Nothing Then inc.Sha.Dispose()
            Catch ex As Exception
                Debug.WriteLine(ex.Message)
            End Try
            If err IsNot Nothing Then
                Try
                    If File.Exists(inc.TempPath) Then File.Delete(inc.TempPath)
                Catch ex As Exception
                    Debug.WriteLine(ex.Message)
                End Try
            End If
        End Try

        If err IsNot Nothing Then
            SafeReply(reply, Wire.FileError(id, 5, err))
            RaiseEvent Failed(inc.Name, err)
        Else
            RaiseEvent Completed(inc.Name, finalPath)
        End If
    End Sub

    Private Sub HandlePeerError(p As Byte())
        If p.Length < 6 Then Return
        Dim id = BitConverter.ToInt32(p, 1)
        Dim msg = Wire.ReadFileErrorText(p)
        Dim name As String = Nothing
        Dim had As Boolean = False
        SyncLock sync
            If cur IsNot Nothing AndAlso cur.Id = id Then
                name = cur.Name
                had = True
                AbortCurrentLocked()
            End If
        End SyncLock
        If had Then RaiseEvent Failed(name, If(String.IsNullOrEmpty(msg), "ألغى المرسل النقل", msg))
    End Sub

    ''' <summary>يُلغي أي استقبال جارٍ (انقطاع الاتصال أو الإيقاف) ويحذف الملف المؤقت.</summary>
    Public Sub AbortPending(reason As String)
        Dim name As String = Nothing
        Dim had As Boolean = False
        SyncLock sync
            If cur IsNot Nothing Then
                name = cur.Name
                had = True
                AbortCurrentLocked()
            End If
        End SyncLock
        If had Then RaiseEvent Failed(name, reason)
    End Sub

    Private Sub AbortCurrentLocked()
        Dim c = cur
        cur = Nothing
        If c Is Nothing Then Return
        Try
            If c.Fs IsNot Nothing Then c.Fs.Dispose()
        Catch ex As Exception
            Debug.WriteLine(ex.Message)
        End Try
        Try
            If c.Sha IsNot Nothing Then c.Sha.Dispose()
        Catch ex As Exception
            Debug.WriteLine(ex.Message)
        End Try
        Try
            If c.TempPath IsNot Nothing AndAlso File.Exists(c.TempPath) Then File.Delete(c.TempPath)
        Catch ex As Exception
            Debug.WriteLine(ex.Message)
        End Try
    End Sub

    Private Shared Sub SafeReply(reply As Action(Of Byte()), frame As Byte())
        If reply Is Nothing OrElse frame Is Nothing Then Return
        Try
            reply(frame)
        Catch ex As Exception
            Debug.WriteLine(ex.Message)
        End Try
    End Sub

    Public Sub Dispose() Implements IDisposable.Dispose
        SyncLock sync
            disposed = True
        End SyncLock
        AbortPending("توقف الاستقبال")
    End Sub
End Class

''' <summary>يرسل الملفات في خيط مستقل على شكل شرائح حتى لا يتأخر الماوس.</summary>
Friend NotInheritable Class FileSender

    Public Event Progress(fileName As String, sent As Long, total As Long)
    Public Event Completed(fileName As String)
    Public Event Failed(fileName As String, reason As String)

    Private ReadOnly sendFrame As Func(Of Byte(), Boolean)
    Private ReadOnly queue As New ConcurrentQueue(Of String)()
    Private ReadOnly startLock As New Object()
    Private worker As Thread

    Private ReadOnly abortLock As New Object()
    Private curId As Integer
    Private curAbort As Boolean
    Private curPeerError As String
    Private nextId As Integer

    ' التحكم في التدفق (Backpressure): المرسل لا يتعدى WindowSize دون انتظار تأكيد من المستقبل
    Private ReadOnly ackLock As New Object()
    Private ReadOnly ackSem As New SemaphoreSlim(0, 1)
    Private ackDone As Long = -1
    Private sentUnacked As Long = 0

    Private Const WindowSize As Long = 524288   ' 512 KB — المرسل لا يتعدى هذا المقدار دون انتظار تأكيد
    Private Const AckThreshold As Long = 262144 ' 256 KB — المستقبل يرسل تأكيداً كل هذا المقدار

    Public Sub New(sendFrame As Func(Of Byte(), Boolean))
        Me.sendFrame = sendFrame
    End Sub

    ''' <summary>يضيف ملفات إلى قائمة الإرسال ويبدأ خيط الإرسال إن لم يكن يعمل.</summary>
    Public Sub Enqueue(paths As String(), connected As Boolean)
        If paths Is Nothing OrElse paths.Length = 0 Then Return
        If Not connected Then
            For Each p In paths
                RaiseEvent Failed(SafeDisplayName(p), "غير متصل بالجهاز الآخر")
            Next
            Return
        End If
        SyncLock startLock
            For Each p In paths
                queue.Enqueue(p)
            Next
            If worker Is Nothing OrElse Not worker.IsAlive Then
                worker = New Thread(AddressOf WorkerLoop)
                worker.IsBackground = True
                worker.Name = "SM-FileSend"
                worker.Start()
            End If
        End SyncLock
    End Sub

    Private Shared Function SafeDisplayName(filePath As String) As String
        Try
            Return Path.GetFileName(filePath)
        Catch ex As Exception
            Debug.WriteLine(ex.Message)
            Return filePath
        End Try
    End Function

    Private Sub WorkerLoop()
        While True
            Dim filePath As String = Nothing
            SyncLock startLock
                If Not queue.TryDequeue(filePath) Then
                    worker = Nothing
                    Return
                End If
            End SyncLock
            SendOne(filePath)
        End While
    End Sub

    Private Sub SendOne(filePath As String)
        Dim displayName = FileUtil.SanitizeFileName(filePath)
        If Not File.Exists(filePath) Then
            RaiseEvent Failed(displayName, "الملف غير موجود")
            Return
        End If
        Dim id = Interlocked.Increment(nextId)
        Dim fs As FileStream = Nothing
        Dim sha As HashAlgorithm = Nothing
        Try
            fs = New FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                                Wire.FileChunkSize, FileOptions.SequentialScan)
            Dim total = fs.Length
            Dim name = FileUtil.SanitizeFileName(Path.GetFileName(filePath))
            SyncLock abortLock
                curId = id
                curAbort = False
                curPeerError = Nothing
            End SyncLock
            SyncLock ackLock
                sentUnacked = 0
                ackDone = -1
            End SyncLock
            ' أفرغ أي إشارة قديمة من إرسال سابق
            While ackSem.Wait(0)
            End While
            If Not sendFrame(Wire.FileStart(id, total, Path.GetFileName(filePath))) Then
                RaiseEvent Failed(name, "انقطع الاتصال")
                Return
            End If
            sha = SHA256.Create()
            Dim buf(Wire.FileChunkSize - 1) As Byte
            Dim sent As Long = 0
            Dim lastTick = Environment.TickCount
            RaiseEvent Progress(name, 0, total)
            While True
                Dim abort As Boolean = False
                Dim reason As String = Nothing
                SyncLock abortLock
                    If curAbort Then
                        abort = True
                        reason = If(curPeerError, "أُلغي النقل")
                    End If
                End SyncLock
                If abort Then
                    RaiseEvent Failed(name, reason)
                    Return
                End If
                Dim n = fs.Read(buf, 0, buf.Length)
                If n <= 0 Then Exit While
                sha.TransformBlock(buf, 0, n, buf, 0)
                If Not sendFrame(Wire.FileData(id, buf, n)) Then
                    RaiseEvent Failed(name, "انقطع الاتصال أثناء الإرسال")
                    Return
                End If
                sent += n
                Dim now = Environment.TickCount
                If now - lastTick >= 100 OrElse sent >= total Then
                    lastTick = now
                    RaiseEvent Progress(name, sent, total)
                End If
                ' التحكم في التدفق: إن تراكمت شرائح غير مؤكدّة أكثر من النافذة، انتظر تأكيداً من المستقبل
                Dim needWait As Boolean = False
                SyncLock ackLock
                    sentUnacked = sent - If(ackDone >= 0, ackDone, 0)
                    needWait = sentUnacked >= WindowSize
                End SyncLock
                While needWait
                    Dim waitOk = ackSem.Wait(15000)   ' مهلة 15 ثانية للتأكيد
                    Dim abortNow As Boolean = False
                    Dim abortReason As String = Nothing
                    SyncLock abortLock
                        abortNow = curAbort
                        abortReason = If(curPeerError, "أُلغي النقل")
                    End SyncLock
                    If abortNow Then
                        RaiseEvent Failed(name, abortReason)
                        Return
                    End If
                    SyncLock ackLock
                        sentUnacked = sent - If(ackDone >= 0, ackDone, 0)
                        needWait = sentUnacked >= WindowSize
                    End SyncLock
                    If Not waitOk AndAlso needWait Then
                        RaiseEvent Failed(name, "توقف مستقبل الملف عن الرد (انتهت المهلة)")
                        Return
                    End If
                End While
            End While
            If sent <> total Then
                sendFrame(Wire.FileError(id, 4, "تغيّر الملف أثناء الإرسال"))
                RaiseEvent Failed(name, "تغيّر الملف أثناء الإرسال")
                Return
            End If
            sha.TransformFinalBlock(New Byte() {}, 0, 0)
            If Not sendFrame(Wire.FileEnd(id, sha.Hash)) Then
                RaiseEvent Failed(name, "انقطع الاتصال أثناء الإرسال")
                Return
            End If
            RaiseEvent Progress(name, total, total)
            RaiseEvent Completed(name)
        Catch ex As Exception
            RaiseEvent Failed(displayName, "تعذر قراءة الملف: " & ex.Message)
            Try
                sendFrame(Wire.FileError(id, 5, "فشل إرسال الملف"))
            Catch ex2 As Exception
                Debug.WriteLine(ex2.Message)
            End Try
        Finally
            SyncLock abortLock
                curId = 0
                curAbort = False
                curPeerError = Nothing
            End SyncLock
            If sha IsNot Nothing Then sha.Dispose()
            If fs IsNot Nothing Then fs.Dispose()
        End Try
    End Sub

    ''' <summary>استلام خطأ من الطرف الآخر يخص الملف الجاري إرساله، أو تأكيد استلام (ACK) للتحكم في التدفق.</summary>
    Public Sub HandlePeerError(p As Byte())
        If p Is Nothing OrElse p.Length < 6 Then Return
        If p(0) = Wire.T_FILE_ACK Then
            HandleFileAck(p)
            Return
        End If
        Dim id = BitConverter.ToInt32(p, 1)
        Dim msg = Wire.ReadFileErrorText(p)
        Dim matched As Boolean = False
        SyncLock abortLock
            If curId <> 0 AndAlso curId = id Then
                curAbort = True
                curPeerError = If(String.IsNullOrEmpty(msg), "رفض الجهاز الآخر الملف", msg)
                matched = True
            End If
        End SyncLock
        If matched Then
            Try
                ackSem.Release()
            Catch ex As SemaphoreFullException
                ' لا مشكلة
            End Try
        End If
    End Sub

    Private Sub HandleFileAck(p As Byte())
        Dim id = BitConverter.ToInt32(p, 1)
        Dim ackReceived As Long = BitConverter.ToInt64(p, 5)
        Dim advanced As Boolean = False
        SyncLock abortLock
            If curId = 0 OrElse curId <> id Then Return
        End SyncLock
        SyncLock ackLock
            If ackReceived >= 0 AndAlso ackReceived > Me.ackDone Then
                Me.ackDone = ackReceived
                advanced = True
            End If
        End SyncLock
        If advanced Then
            Try
                ackSem.Release()
            Catch ex As SemaphoreFullException
                ' إشارة موجودة مسبقاً — لا مشكلة
            End Try
        End If
    End Sub

    ''' <summary>يُلغي الإرسال الجاري (عند انقطاع الاتصال أو الإيقاف) ويُخطر ببقية الملفات المنتظرة.</summary>
    Public Sub CancelAll(reason As String)
        Dim dropped As New List(Of String)()
        SyncLock startLock
            Dim p As String = Nothing
            While queue.TryDequeue(p)
                dropped.Add(p)
            End While
        End SyncLock
        SyncLock abortLock
            If curId <> 0 Then
                curAbort = True
                curPeerError = reason
            End If
        End SyncLock
        ' حرر المرسل إن كان ينتظر تأكيداً حتى يخرج فوراً
        Try
            ackSem.Release()
        Catch ex As SemaphoreFullException
            ' لا مشكلة
        End Try
        For Each f In dropped
            RaiseEvent Failed(SafeDisplayName(f), reason)
        Next
    End Sub
End Class
