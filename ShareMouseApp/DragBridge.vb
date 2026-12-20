Option Strict On
Option Explicit On

Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.IO
Imports System.Threading

''' <summary>منطق مشترك لنقل السحب: إعداد القائمة، الإرسال، الاستلام الاحتياطي، والتنظيف.</summary>
Friend NotInheritable Class DragBridge
    Public Event Progress(fileName As String, done As Long, total As Long)
    Public Event Completed(stagingDirectory As String)
    Public Event Failed(reason As String)

    Private ReadOnly ip As String
    Private ReadOnly port As Integer
    Private ReadOnly key As Byte()
    Private ReadOnly maxBytes As Long
    Private activeClient As DragTransferClient
    Private ReadOnly sync As New Object()

    Public Sub New(targetIp As String, dataPort As Integer, baseKey As Byte(), maxTransferBytes As Long)
        ip = targetIp
        port = dataPort
        key = baseKey
        maxBytes = maxTransferBytes
    End Sub

    Public Shared ReadOnly Property StagingRoot As String
        Get
            Return Path.Combine(Path.GetTempPath(), "ShareMouse")
        End Get
    End Property

    ''' <summary>يحذف مجلدات drop- الأقدم من ساعة عند بدء التشغيل.</summary>
    Public Shared Sub CleanupOldStaging()
        Try
            If Not Directory.Exists(StagingRoot) Then Return
            Dim limit = DateTime.UtcNow.AddHours(-1)
            For Each d In Directory.GetDirectories(StagingRoot, "drop-*")
                Try
                    If Directory.GetLastWriteTimeUtc(d) < limit Then Directory.Delete(d, True)
                Catch ex As Exception
                    Debug.WriteLine(ex.Message)
                End Try
            Next
        Catch ex As Exception
            Debug.WriteLine(ex.Message)
        End Try
    End Sub

    Public Sub BeginSend(paths As String(), transferId As Integer)
        Dim entries As New List(Of DragEntry)()
        Dim total As Long = 0
        Try
            For Each p In paths
                AddPath(p, Path.GetFileName(p.TrimEnd("\"c, "/"c)), entries, total)
            Next
        Catch ex As Exception
            RaiseEvent Failed(ex.Message)
            Return
        End Try
        If entries.Count = 0 Then
            RaiseEvent Failed("لا توجد ملفات للنقل")
            Return
        End If
        If maxBytes > 0 AndAlso total > maxBytes Then
            RaiseEvent Failed("حجم النقل يتجاوز الحد المسموح (" & (maxBytes \ 1073741824L).ToString() & " GB)")
            Return
        End If

        Dim client As New DragTransferClient()
        SyncLock sync
            If activeClient IsNot Nothing Then client.Cancel()
            activeClient = client
        End SyncLock
        AddHandler client.Progress, Sub(n As String, d As Long, t As Long) RaiseEvent Progress(n, d, t)
        AddHandler client.Completed,
            Sub()
                DragLog.Write("Send completed id=" & transferId.ToString())
                RaiseEvent Completed(Nothing)
            End Sub
        AddHandler client.Failed,
            Sub(r As String)
                DragLog.Write("Send failed id=" & transferId.ToString() & ": " & r)
                RaiseEvent Failed(r)
            End Sub
        DragLog.Write("BeginSend queued id=" & transferId.ToString() & " files=" & entries.Count.ToString() &
                      " bytes=" & total.ToString())
        ThreadPool.QueueUserWorkItem(
            Sub(state)
                Dim ok = client.Send(ip, port, key, entries, transferId)
                If Not ok Then
                    SyncLock sync
                        If activeClient Is client Then activeClient = Nothing
                    End SyncLock
                End If
            End Sub)
    End Sub

    Public Sub Cancel()
        Dim c As DragTransferClient
        SyncLock sync
            c = activeClient
            activeClient = Nothing
        End SyncLock
        If c IsNot Nothing Then c.Cancel()
    End Sub

    Private Sub AddPath(path As String, rel As String, entries As List(Of DragEntry), ByRef total As Long)
        If String.IsNullOrEmpty(path) Then Return
        If Directory.Exists(path) Then
            entries.Add(New DragEntry With {.RelPath = rel, .IsDir = True, .MTime = Directory.GetLastWriteTimeUtc(path).Ticks})
            For Each child In Directory.GetFileSystemEntries(path)
                AddPath(child, rel & "\" & System.IO.Path.GetFileName(child.TrimEnd("\"c, "/"c)), entries, total)
            Next
        ElseIf File.Exists(path) Then
            Dim fi As New FileInfo(path)
            entries.Add(New DragEntry With {.RelPath = rel, .Size = fi.Length, .IsDir = False,
                                            .MTime = fi.LastWriteTimeUtc.Ticks, .SourcePath = fi.FullName})
            total += fi.Length
        End If
    End Sub

    ''' <summary>ينسخ محتويات مجلد المؤقت إلى مجلد الاستلام دون استبدال أي ملف موجود.</summary>
    Public Shared Function CopyToFallback(stagingDir As String, fallbackDir As String) As Integer
        If String.IsNullOrEmpty(stagingDir) OrElse Not Directory.Exists(stagingDir) Then Return 0
        Try
            Directory.CreateDirectory(fallbackDir)
            Dim root = Path.GetFullPath(stagingDir)
            Dim count As Integer = 0
            For Each f In Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                Dim rel = f.Substring(root.Length).TrimStart("\"c)
                Dim destDir = Path.Combine(fallbackDir, Path.GetDirectoryName(rel))
                If Not String.IsNullOrEmpty(destDir) Then Directory.CreateDirectory(destDir)
                Dim dest = FileUtil.UniquePath(destDir, Path.GetFileName(rel))
                File.Copy(f, dest, False)
                count += 1
            Next
            Return count
        Catch ex As Exception
            Debug.WriteLine("CopyToFallback: " & ex.Message)
            Throw
        End Try
    End Function
End Class
