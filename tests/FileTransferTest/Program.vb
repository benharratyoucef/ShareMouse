Option Strict On
Option Explicit On

Imports System.Collections.Concurrent
Imports System.IO
Imports System.Linq
Imports System.Net
Imports System.Net.Sockets
Imports System.Security.Cryptography
Imports System.Text
Imports System.Threading

Friend Module Program

    Private ReadOnly received As New ConcurrentBag(Of String)()
    Private ReadOnly failed As New ConcurrentBag(Of String)()
    Private ReadOnly sendDone As New ConcurrentBag(Of String)()
    Private ReadOnly sendFail As New ConcurrentBag(Of String)()
    Private ReadOnly failures As New List(Of String)()

    Private Function Check(cond As Boolean, label As String) As Boolean
        If cond Then
            Console.WriteLine("PASS: " & label)
            Return True
        End If
        Console.WriteLine("FAIL: " & label)
        failures.Add(label)
        Return False
    End Function

    Private Function HashSha(data As Byte()) As Byte()
        Using h = SHA256.Create()
            Return h.ComputeHash(data)
        End Using
    End Function

    Private Function SameBytes(a As Byte(), b As Byte()) As Boolean
        If a Is Nothing OrElse b Is Nothing OrElse a.Length <> b.Length Then Return False
        For i = 0 To a.Length - 1
            If a(i) <> b(i) Then Return False
        Next
        Return True
    End Function

    Private Function SendNow(ch As SecureChannel, frame As Byte()) As Boolean
        Try
            ch.Send(frame)
            Return True
        Catch ex As Exception
            Console.WriteLine("send failed: " & ex.Message)
            Return False
        End Try
    End Function

    Private Function WaitUntil(cond As Func(Of Boolean), timeoutMs As Integer) As Boolean
        Dim deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs)
        While DateTime.UtcNow < deadline
            If cond() Then Return True
            Thread.Sleep(25)
        End While
        Return cond()
    End Function

    Sub Main()
        Dim baseDir = Path.Combine(Path.GetTempPath(), "sm-test-" & Guid.NewGuid().ToString("N"))
        Dim sendDir = Path.Combine(baseDir, "send")
        Dim recvDir = Path.Combine(baseDir, "recv")
        Directory.CreateDirectory(sendDir)
        Directory.CreateDirectory(recvDir)

        Dim listener As TcpListener = Nothing
        Dim acceptThread As Thread = Nothing
        Dim client As TcpClient = Nothing
        Try
            listener = New TcpListener(IPAddress.Loopback, 0)
            listener.Start()
            Dim port = CType(listener.LocalEndpoint, IPEndPoint).Port
            Dim key = Crypto.DeriveKey("TEST-CODE-8")

            acceptThread = New Thread(
                Sub()
                    Try
                        Using c = listener.AcceptTcpClient()
                            c.NoDelay = True
                            Dim srvCh = SecureChannel.ServerHandshake(c, key, 15000)
                            Dim receiver As New FileReceiver(recvDir)
                            AddHandler receiver.Completed,
                                Sub(n As String, savedPath As String)
                                    received.Add(n & "|" & savedPath)
                                End Sub
                            AddHandler receiver.Failed,
                                Sub(n As String, reason As String)
                                    failed.Add(n & "|" & reason)
                                End Sub
                            While srvCh.Alive
                                Try
                                    Dim pkt = srvCh.Receive()
                                    receiver.Process(pkt, Sub(f) SendNow(srvCh, f))
                                Catch ex As Exception
                                    Exit While
                                End Try
                            End While
                        End Using
                    Catch ex As Exception
                        failed.Add("SERVER|" & ex.Message)
                    End Try
                End Sub)
            acceptThread.IsBackground = True
            acceptThread.Start()

            client = New TcpClient()
            client.NoDelay = True
            client.Connect(IPAddress.Loopback, port)
            Dim ch = SecureChannel.ClientHandshake(client, key, 15000)
            Dim sender As New FileSender(Function(frame) SendNow(ch, frame))
            AddHandler sender.Completed, Sub(n As String) sendDone.Add(n)
            AddHandler sender.Failed, Sub(n As String, r As String) sendFail.Add(n & "|" & r)

            ' خيط قراءة ردود المستقبل (ACK/ERROR) — ضروري للتحكم في التدفق
            Dim readThread As New Thread(
                Sub()
                    While ch.Alive
                        Try
                            Dim pkt = ch.Receive()
                            If pkt IsNot Nothing AndAlso pkt.Length > 0 Then
                                Dim t = pkt(0)
                                If t = Wire.T_FILE_ACK OrElse t = Wire.T_FILE_ERR Then
                                    sender.HandlePeerError(pkt)
                                End If
                            End If
                        Catch ex As Exception
                            Exit While
                        End Try
                    End While
                End Sub)
            readThread.IsBackground = True
            readThread.Start()

            ' --- تجهيز الملفات ---
            Dim textContent = Encoding.UTF8.GetBytes(String.Concat(Enumerable.Repeat("مرحبا ShareMouse — نقل ملفات آمن 12345" & vbLf, 6000)))
            Dim textFile = Path.Combine(sendDir, "تقرير عربي.txt")
            File.WriteAllBytes(textFile, textContent)

            Dim emptyFile = Path.Combine(sendDir, "empty.bin")
            File.WriteAllBytes(emptyFile, New Byte() {})

            Dim bigContent(2 * 1024 * 1024 + 123) As Byte
            Dim rnd As New Random(12345)
            rnd.NextBytes(bigContent)
            Dim bigFile = Path.Combine(sendDir, "big.bin")
            File.WriteAllBytes(bigFile, bigContent)

            File.WriteAllText(Path.Combine(recvDir, "dup.txt"), "old content")
            Dim dupFile = Path.Combine(sendDir, "dup.txt")
            File.WriteAllText(dupFile, "new content")

            ' --- إرسال 4 ملفات دفعة واحدة ---
            sender.Enqueue(New String() {textFile, emptyFile, bigFile, dupFile}, True)
            Dim gotAll = WaitUntil(Function() received.Count >= 4, 30000)
            Check(gotAll, "استلام 4 ملفات خلال المهلة")
            Check(sendFail.IsEmpty, "لا أخطاء في الإرسال")
            Check(sendDone.Count = 4, "أحداث اكتمال الإرسال = 4")

            Dim savedText = Path.Combine(recvDir, "تقرير عربي.txt")
            Check(File.Exists(savedText), "حفظ الملف النصي بالاسم العربي")
            If File.Exists(savedText) Then Check(SameBytes(File.ReadAllBytes(savedText), textContent), "تطابق محتوى الملف النصي")

            Dim savedEmpty = Path.Combine(recvDir, "empty.bin")
            Check(File.Exists(savedEmpty) AndAlso New FileInfo(savedEmpty).Length = 0, "ملف 0 بايت")

            Dim savedBig = Path.Combine(recvDir, "big.bin")
            Check(File.Exists(savedBig), "حفظ الملف الكبير (2MB+)")
            If File.Exists(savedBig) Then Check(SameBytes(File.ReadAllBytes(savedBig), bigContent), "تطابق محتوى الملف الكبير")

            Check(File.ReadAllText(Path.Combine(recvDir, "dup.txt")) = "old content", "الملف الموجود لم يُستبدل")
            Dim savedDup = Path.Combine(recvDir, "dup (1).txt")
            Check(File.Exists(savedDup) AndAlso File.ReadAllText(savedDup) = "new content", "إعادة التسمية عند تكرار الاسم")

            Check(Directory.GetFiles(recvDir, ".sm-*.part").Length = 0, "لا ملفات مؤقتة متبقية")

            ' --- اسم ضار يحاول الخروج من المجلد ---
            Dim evilData = Encoding.UTF8.GetBytes("traversal payload")
            Dim evilId = 5000
            SendNow(ch, Wire.FileStart(evilId, evilData.Length, "..\evil.txt"))
            SendNow(ch, Wire.FileData(evilId, evilData, evilData.Length))
            SendNow(ch, Wire.FileEnd(evilId, HashSha(evilData)))

            Dim insideEvil = Path.Combine(recvDir, "evil.txt")
            Dim outsideEvil = Path.Combine(Path.GetDirectoryName(recvDir), "evil.txt")
            WaitUntil(Function() File.Exists(insideEvil), 5000)
            Check(File.Exists(insideEvil), "تنظيف الاسم الضار: الملف حُفظ داخل مجلد الاستقبال")
            Check(Not File.Exists(outsideEvil), "تنظيف الاسم الضار: لا ملف خارج المجلد")
            If File.Exists(insideEvil) Then Check(SameBytes(File.ReadAllBytes(insideEvil), evilData), "تطابق محتوى الملف الضار بعد التنظيف")

            ' --- بصمة خاطئة يجب أن تُرفض ---
            Dim badData = Encoding.UTF8.GetBytes("bad hash payload")
            Dim badId = 5001
            SendNow(ch, Wire.FileStart(badId, badData.Length, "bad.txt"))
            SendNow(ch, Wire.FileData(badId, badData, badData.Length))
            SendNow(ch, Wire.FileEnd(badId, New Byte(31) {}))
            Dim gotBadFail = WaitUntil(Function() failed.Any(Function(x) x.Contains("bad.txt") AndAlso x.Contains("SHA-256")), 5000)
            Check(gotBadFail, "رفض الملف ذي البصمة الخاطئة")
            Check(Not File.Exists(Path.Combine(recvDir, "bad.txt")), "عدم حفظ الملف الفاشل")
            Check(Directory.GetFiles(recvDir, ".sm-*.part").Length = 0, "حذف الملف المؤقت بعد الفشل")

            ' --- ملف كبير 50MB للتحقق من التحكم في التدفق (لا deadlock) ---
            Dim big50Size As Integer = 50 * 1024 * 1024
            Dim big50Data(big50Size - 1) As Byte
            Dim rnd50 As New Random(54321)
            rnd50.NextBytes(big50Data)
            Dim big50File = Path.Combine(sendDir, "big50.bin")
            File.WriteAllBytes(big50File, big50Data)
            Dim before50 = received.Count
            sender.Enqueue(New String() {big50File}, True)
            Dim got50 = WaitUntil(Function() received.Count > before50, 60000)
            Check(got50, "استلام ملف 50MB خلال المهلة")
            Dim saved50 = Path.Combine(recvDir, "big50.bin")
            Check(File.Exists(saved50), "حفظ ملف 50MB")
            If File.Exists(saved50) Then Check(SameBytes(File.ReadAllBytes(saved50), big50Data), "تطابق محتوى ملف 50MB")
            Dim big50Fails = sendFail.Where(Function(x) x.Contains("big50.bin")).ToList()
            For Each f In big50Fails
                Console.WriteLine("BIG50 FAIL: " & f)
            Next
            If big50Fails.Count = 0 AndAlso Not got50 Then
                For Each f In sendFail
                    Console.WriteLine("SENDFAIL: " & f)
                Next
                For Each f In failed
                    Console.WriteLine("RECVFAIL: " & f)
                Next
            End If
            Check(big50Fails.Count = 0, "لا فشل أثناء إرسال 50MB")

            ch.Close()
        Catch ex As Exception
            Console.WriteLine("EXCEPTION: " & ex.ToString())
            failures.Add("exception")
        Finally
            Try
                If client IsNot Nothing Then client.Close()
            Catch ex As Exception
                Console.WriteLine(ex.Message)
            End Try
            Try
                If listener IsNot Nothing Then listener.Stop()
            Catch ex As Exception
                Console.WriteLine(ex.Message)
            End Try
            If acceptThread IsNot Nothing Then acceptThread.Join(2000)
            Try
                Directory.Delete(baseDir, True)
            Catch ex As Exception
                Console.WriteLine("cleanup: " & ex.Message)
            End Try
        End Try

        If failures.Count = 0 Then
            Console.WriteLine("ALL TESTS PASSED")
            Environment.ExitCode = 0
        Else
            Console.WriteLine("FAILED: " & failures.Count)
            Environment.ExitCode = 1
        End If
    End Sub
End Module
