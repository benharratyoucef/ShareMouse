Imports System.IO
Imports System.Net
Imports System.Net.Sockets
Imports System.Security.Cryptography
Imports System.Text
Imports System.Threading

Friend Enum ScreenSide As Integer
    Right = 0
    Left = 1
    Top = 2
    Bottom = 3
End Enum

Friend Class AuthException
    Inherits Exception
    Public Sub New(message As String)
        MyBase.New(message)
    End Sub
End Class

''' <summary>صيغة الرسائل الثنائية (أصغر وأسرع بكثير من النصوص).</summary>
Friend Module Wire
    Friend Const Port As Integer = 11000

    Friend Const T_MOVE As Byte = 1
    Friend Const T_BTN As Byte = 2
    Friend Const T_WHEEL As Byte = 3
    Friend Const T_KEY As Byte = 4
    Friend Const T_ENTER As Byte = 5      ' المرسل -> المستقبل : ابدأ التحكم
    Friend Const T_LEAVE As Byte = 6      ' المستقبل -> المرسل : أعد التحكم لي
    Friend Const T_PING As Byte = 7
    Friend Const T_PONG As Byte = 8
    Friend Const T_RELEASE As Byte = 9    ' المرسل -> المستقبل : انتهى التحكم، حرّر كل شيء
    Friend Const T_CLIP As Byte = 10
    Friend Const T_FILE_START As Byte = 11  ' [11][id:4][total:8][name:UTF8...]
    Friend Const T_FILE_DATA As Byte = 12   ' [12][id:4][chunk bytes...]
    Friend Const T_FILE_END As Byte = 13    ' [13][id:4][sha256:32]
    Friend Const T_FILE_ERR As Byte = 14    ' [14][id:4][code:1][msg:UTF8...]
    Friend Const T_FILE_ACK As Byte = 15    ' [15][id:4][ackDone:8] تأكيد استلام شرائح (للتحكم في التدفق)
    Friend Const T_DRAG_BEGIN As Byte = 16  ' [16][id:4][count:4][total:8][side:1][ratio:2]
    Friend Const T_DRAG_CANCEL As Byte = 17 ' [17][id:4]
    Friend Const T_DRAG_DROP As Byte = 18   ' [18][id:4] (محجوز للتوافق المستقبلي)
    Friend Const DataPortOffset As Integer = 1
    Friend Const FileChunkSize As Integer = 65536
    Friend Const FileMaxNameBytes As Integer = 1024

    Private Function Clamp16(v As Integer) As Short
        Return CShort(Math.Max(-32768, Math.Min(32767, v)))
    End Function

    Friend Function Move(dx As Integer, dy As Integer) As Byte()
        Dim b(4) As Byte
        b(0) = T_MOVE
        Buffer.BlockCopy(BitConverter.GetBytes(Clamp16(dx)), 0, b, 1, 2)
        Buffer.BlockCopy(BitConverter.GetBytes(Clamp16(dy)), 0, b, 3, 2)
        Return b
    End Function

    Friend Function Button(id As Byte, down As Boolean) As Byte()
        Return New Byte() {T_BTN, id, If(down, CByte(1), CByte(0))}
    End Function

    Friend Function Wheel(dx As Integer, dy As Integer) As Byte()
        Dim b(4) As Byte
        b(0) = T_WHEEL
        Buffer.BlockCopy(BitConverter.GetBytes(Clamp16(dx)), 0, b, 1, 2)
        Buffer.BlockCopy(BitConverter.GetBytes(Clamp16(dy)), 0, b, 3, 2)
        Return b
    End Function

    Friend Function Key(vk As Integer, scan As Integer, isUp As Boolean, isExt As Boolean) As Byte()
        Dim b(5) As Byte
        b(0) = T_KEY
        Buffer.BlockCopy(BitConverter.GetBytes(CUShort(vk And 65535)), 0, b, 1, 2)
        Buffer.BlockCopy(BitConverter.GetBytes(CUShort(scan And 65535)), 0, b, 3, 2)
        b(5) = CByte((If(isUp, 1, 0)) Or (If(isExt, 2, 0)))
        Return b
    End Function

    Private Function RatioToUShort(r As Double) As UShort
        Return CUShort(Math.Max(0, Math.Min(10000, CInt(Math.Round(r * 10000.0)))))
    End Function

    Friend Function Enter(side As ScreenSide, ratio As Double) As Byte()
        Dim b(3) As Byte
        b(0) = T_ENTER
        b(1) = CByte(side)
        Buffer.BlockCopy(BitConverter.GetBytes(RatioToUShort(ratio)), 0, b, 2, 2)
        Return b
    End Function

    Friend Function Leave(ratio As Double) As Byte()
        Dim b(2) As Byte
        b(0) = T_LEAVE
        Buffer.BlockCopy(BitConverter.GetBytes(RatioToUShort(ratio)), 0, b, 1, 2)
        Return b
    End Function

    Friend Function Release() As Byte()
        Return New Byte() {T_RELEASE}
    End Function

    Friend Function Ping(tick As Integer) As Byte()
        Dim b(4) As Byte
        b(0) = T_PING
        Buffer.BlockCopy(BitConverter.GetBytes(tick), 0, b, 1, 4)
        Return b
    End Function

    Friend Function Pong(tick As Integer) As Byte()
        Dim b(4) As Byte
        b(0) = T_PONG
        Buffer.BlockCopy(BitConverter.GetBytes(tick), 0, b, 1, 4)
        Return b
    End Function

    Friend Function Clip(text As String) As Byte()
        If text.Length > 200000 Then text = text.Substring(0, 200000)
        Dim t = Encoding.UTF8.GetBytes(text)
        Dim b(t.Length) As Byte
        b(0) = T_CLIP
        Buffer.BlockCopy(t, 0, b, 1, t.Length)
        Return b
    End Function

    Friend Function FileStart(id As Integer, totalBytes As Long, fileName As String) As Byte()
        Dim nameBytes = Encoding.UTF8.GetBytes(If(fileName, ""))
        If nameBytes.Length > FileMaxNameBytes Then Array.Resize(nameBytes, FileMaxNameBytes)
        Dim b(13 + nameBytes.Length - 1) As Byte
        b(0) = T_FILE_START
        Buffer.BlockCopy(BitConverter.GetBytes(id), 0, b, 1, 4)
        Buffer.BlockCopy(BitConverter.GetBytes(totalBytes), 0, b, 5, 8)
        If nameBytes.Length > 0 Then Buffer.BlockCopy(nameBytes, 0, b, 13, nameBytes.Length)
        Return b
    End Function

    Friend Function FileData(id As Integer, data As Byte(), count As Integer) As Byte()
        If data Is Nothing Then count = 0
        If count < 0 Then count = 0
        If count > data.Length Then count = data.Length
        Dim b(5 + count - 1) As Byte
        b(0) = T_FILE_DATA
        Buffer.BlockCopy(BitConverter.GetBytes(id), 0, b, 1, 4)
        If count > 0 Then Buffer.BlockCopy(data, 0, b, 5, count)
        Return b
    End Function

    Friend Function FileEnd(id As Integer, hash As Byte()) As Byte()
        Dim b(36) As Byte
        b(0) = T_FILE_END
        Buffer.BlockCopy(BitConverter.GetBytes(id), 0, b, 1, 4)
        If hash IsNot Nothing AndAlso hash.Length >= 32 Then Buffer.BlockCopy(hash, 0, b, 5, 32)
        Return b
    End Function

    Friend Function FileError(id As Integer, code As Byte, message As String) As Byte()
        Dim m = Encoding.UTF8.GetBytes(If(message, ""))
        If m.Length > 512 Then Array.Resize(m, 512)
        Dim b(5 + m.Length) As Byte
        b(0) = T_FILE_ERR
        Buffer.BlockCopy(BitConverter.GetBytes(id), 0, b, 1, 4)
        b(5) = code
        If m.Length > 0 Then Buffer.BlockCopy(m, 0, b, 6, m.Length)
        Return b
    End Function

    Friend Function ReadFileName(p As Byte()) As String
        If p Is Nothing OrElse p.Length <= 13 Then Return ""
        Return Encoding.UTF8.GetString(p, 13, p.Length - 13)
    End Function

    Friend Function ReadFileHash(p As Byte()) As Byte()
        If p Is Nothing OrElse p.Length < 37 Then Return Nothing
        Dim h(31) As Byte
        Buffer.BlockCopy(p, 5, h, 0, 32)
        Return h
    End Function

    Friend Function ReadFileErrorText(p As Byte()) As String
        If p Is Nothing OrElse p.Length <= 6 Then Return ""
        Return Encoding.UTF8.GetString(p, 6, p.Length - 6)
    End Function

    Friend Function FileAck(id As Integer, ackDone As Long) As Byte()
        Dim b(12) As Byte
        b(0) = T_FILE_ACK
        Buffer.BlockCopy(BitConverter.GetBytes(id), 0, b, 1, 4)
        Buffer.BlockCopy(BitConverter.GetBytes(ackDone), 0, b, 5, 8)
        Return b
    End Function

    Friend Function ReadFileAck(p As Byte()) As Long
        If p Is Nothing OrElse p.Length < 13 Then Return -1
        Return BitConverter.ToInt64(p, 1)
    End Function

    Friend Function DragBegin(id As Integer, count As Integer, totalBytes As Long, side As ScreenSide, ratio As Double) As Byte()
        Dim b(19) As Byte   ' 1 type + 4 id + 4 count + 8 total + 1 side + 2 ratio = 20 bytes
        b(0) = T_DRAG_BEGIN
        Buffer.BlockCopy(BitConverter.GetBytes(id), 0, b, 1, 4)
        Buffer.BlockCopy(BitConverter.GetBytes(count), 0, b, 5, 4)
        Buffer.BlockCopy(BitConverter.GetBytes(totalBytes), 0, b, 9, 8)
        b(17) = CByte(side)
        Buffer.BlockCopy(BitConverter.GetBytes(RatioToUShort(ratio)), 0, b, 18, 2)
        Return b
    End Function

    Friend Function DragCancel(id As Integer) As Byte()
        Dim b(4) As Byte
        b(0) = T_DRAG_CANCEL
        Buffer.BlockCopy(BitConverter.GetBytes(id), 0, b, 1, 4)
        Return b
    End Function

    Friend Function DragDrop(id As Integer) As Byte()
        Dim b(4) As Byte
        b(0) = T_DRAG_DROP
        Buffer.BlockCopy(BitConverter.GetBytes(id), 0, b, 1, 4)
        Return b
    End Function

    Friend ReadOnly Property DragId(p As Byte()) As Integer
        Get
            If p Is Nothing OrElse p.Length < 5 Then Return 0
            Return BitConverter.ToInt32(p, 1)
        End Get
    End Property

    Friend ReadOnly Property DragCount(p As Byte()) As Integer
        Get
            If p Is Nothing OrElse p.Length < 9 Then Return 0
            Return BitConverter.ToInt32(p, 5)
        End Get
    End Property

    Friend ReadOnly Property DragTotal(p As Byte()) As Long
        Get
            If p Is Nothing OrElse p.Length < 17 Then Return 0
            Return BitConverter.ToInt64(p, 9)
        End Get
    End Property

    Friend ReadOnly Property DragSide(p As Byte()) As ScreenSide
        Get
            If p Is Nothing OrElse p.Length < 18 Then Return ScreenSide.Right
            Return CType(p(17), ScreenSide)
        End Get
    End Property

    Friend ReadOnly Property DragRatio(p As Byte()) As Double
        Get
            If p Is Nothing OrElse p.Length < 20 Then Return 0.5
            Return ReadRatio(p, 18)
        End Get
    End Property

    Friend Function ReadRatio(p As Byte(), offset As Integer) As Double
        Return BitConverter.ToUInt16(p, offset) / 10000.0
    End Function

    Friend Function ReadText(p As Byte()) As String
        Return Encoding.UTF8.GetString(p, 1, p.Length - 1)
    End Function
End Module

Friend Module Crypto
    Private ReadOnly Salt As Byte() = Encoding.UTF8.GetBytes("ShareMouseApp.v2.salt")

    ''' <summary>رمز الاقتران -> مفتاح 256 بت.</summary>
    Friend Function DeriveKey(code As String) As Byte()
        Dim norm = code.Trim().ToUpperInvariant().Replace("-", "").Replace(" ", "")
        Using kdf As New Rfc2898DeriveBytes(norm, Salt, 20000)
            Return kdf.GetBytes(32)
        End Using
    End Function

    Friend Function Hmac(key As Byte(), data As Byte()) As Byte()
        Using h As New HMACSHA256(key)
            Return h.ComputeHash(data)
        End Using
    End Function

    Friend Function RandomBytes(n As Integer) As Byte()
        Dim b(n - 1) As Byte
        Using r As New RNGCryptoServiceProvider()
            r.GetBytes(b)
        End Using
        Return b
    End Function

    Friend Function Concat(ParamArray parts As Byte()()) As Byte()
        Dim total As Integer = 0
        For Each p In parts
            total += p.Length
        Next
        Dim res(total - 1) As Byte
        Dim o As Integer = 0
        For Each p In parts
            Buffer.BlockCopy(p, 0, res, o, p.Length)
            o += p.Length
        Next
        Return res
    End Function

    Friend Function Tag(c As Char) As Byte()
        Return New Byte() {CByte(Convert.ToInt32(c))}
    End Function

    Friend Function ConstEq(a As Byte(), b As Byte(), n As Integer) As Boolean
        If a.Length < n OrElse b.Length < n Then Return False
        Dim diff As Integer = 0
        For i = 0 To n - 1
            diff = diff Or (a(i) Xor b(i))
        Next
        Return diff = 0
    End Function
End Module

''' <summary>قناة TCP موثّقة: كل رسالة موقّعة بـ HMAC مع عدّاد تسلسلي (تمنع التزوير وإعادة الإرسال).</summary>
Friend NotInheritable Class SecureChannel
    Private Const MaxFrame As Integer = 1048576
    Private ReadOnly client As TcpClient
    Private ReadOnly stream As NetworkStream
    Private ReadOnly macSend As HMACSHA256
    Private ReadOnly macRecv As HMACSHA256
    Private ReadOnly sendDir As Byte
    Private ReadOnly recvDir As Byte
    Private sendSeq As Long
    Private recvSeq As Long
    Private ReadOnly sendLock As New Object()
    Private closedFlag As Integer

    Private Sub New(c As TcpClient, sessionKey As Byte(), isClient As Boolean)
        client = c
        stream = c.GetStream()
        macSend = New HMACSHA256(sessionKey)
        macRecv = New HMACSHA256(sessionKey)
        sendDir = If(isClient, CByte(1), CByte(2))
        recvDir = If(isClient, CByte(2), CByte(1))
    End Sub

    Public ReadOnly Property Alive As Boolean
        Get
            Return closedFlag = 0
        End Get
    End Property

    Public ReadOnly Property RemoteAddress As String
        Get
            Try
                Return CType(client.Client.RemoteEndPoint, IPEndPoint).Address.ToString()
            Catch
                Return "?"
            End Try
        End Get
    End Property

    Public Sub Close()
        If Interlocked.Exchange(closedFlag, 1) = 0 Then
            Try
                stream.Close()
            Catch
            End Try
            Try
                client.Close()
            Catch
            End Try
        End If
    End Sub

    Public Sub Send(payload As Byte())
        If closedFlag <> 0 Then Throw New IOException("closed")
        SyncLock sendLock
            Dim n = payload.Length
            Dim frame(4 + n + 8 - 1) As Byte
            Buffer.BlockCopy(BitConverter.GetBytes(n), 0, frame, 0, 4)
            Buffer.BlockCopy(payload, 0, frame, 4, n)
            Dim tag = ComputeMac(macSend, sendDir, sendSeq, payload)
            Buffer.BlockCopy(tag, 0, frame, 4 + n, 8)
            sendSeq += 1
            stream.Write(frame, 0, frame.Length)
        End SyncLock
    End Sub

    Public Function Receive() As Byte()
        Dim lenBuf = ReadExact(stream, 4)
        Dim n = BitConverter.ToInt32(lenBuf, 0)
        If n <= 0 OrElse n > MaxFrame Then Throw New IOException("bad frame")
        Dim payload = ReadExact(stream, n)
        Dim tag = ReadExact(stream, 8)
        Dim expected = ComputeMac(macRecv, recvDir, recvSeq, payload)
        If Not Crypto.ConstEq(tag, expected, 8) Then Throw New IOException("bad mac")
        recvSeq += 1
        Return payload
    End Function

    Private Shared Function ComputeMac(h As HMACSHA256, dir As Byte, seq As Long, payload As Byte()) As Byte()
        Dim buf(8 + payload.Length) As Byte
        buf(0) = dir
        Buffer.BlockCopy(BitConverter.GetBytes(seq), 0, buf, 1, 8)
        Buffer.BlockCopy(payload, 0, buf, 9, payload.Length)
        Return h.ComputeHash(buf)
    End Function

    Private Shared Function ReadExact(s As NetworkStream, count As Integer) As Byte()
        Dim buf(count - 1) As Byte
        Dim got As Integer = 0
        While got < count
            Dim r = s.Read(buf, got, count - got)
            If r <= 0 Then Throw New EndOfStreamException()
            got += r
        End While
        Return buf
    End Function

    ' ---------------- المصافحة (Handshake) ----------------

    Private Shared ReadOnly Magic As Byte() = New Byte() {&H53, &H4D, &H32}   ' "SM2"

    ''' <summary>جهة المرسل (العميل): يثبت معرفته بالرمز ويتحقق من أن الطرف الآخر يعرفه أيضاً.</summary>
    Friend Shared Function ClientHandshake(c As TcpClient, baseKey As Byte(), readTimeoutMs As Integer) As SecureChannel
        Dim s = c.GetStream()
        s.ReadTimeout = 5000
        s.WriteTimeout = 5000
        Dim hdr = ReadExact(s, 3 + 16)
        If hdr(0) <> Magic(0) OrElse hdr(1) <> Magic(1) OrElse hdr(2) <> Magic(2) Then
            Throw New IOException("ليس خادم ShareMouse")
        End If
        Dim nonceR(15) As Byte
        Buffer.BlockCopy(hdr, 3, nonceR, 0, 16)
        Dim nonceS = Crypto.RandomBytes(16)
        Dim proof = Crypto.Hmac(baseKey, Crypto.Concat(Crypto.Tag("C"c), nonceR, nonceS))
        Dim resp = Crypto.Concat(nonceS, proof)
        s.Write(resp, 0, resp.Length)
        Dim status = ReadExact(s, 1)
        If status(0) <> 1 Then Throw New AuthException("رمز الاقتران غير صحيح")
        Dim srvProof = ReadExact(s, 32)
        Dim expected = Crypto.Hmac(baseKey, Crypto.Concat(Crypto.Tag("S"c), nonceS, nonceR))
        If Not Crypto.ConstEq(srvProof, expected, 32) Then Throw New AuthException("فشل التحقق من الحاسوب الثاني")
        Dim sessKey = Crypto.Hmac(baseKey, Crypto.Concat(Crypto.Tag("K"c), nonceR, nonceS))
        s.ReadTimeout = readTimeoutMs
        Return New SecureChannel(c, sessKey, True)
    End Function

    ''' <summary>جهة المستقبل (الخادم).</summary>
    Friend Shared Function ServerHandshake(c As TcpClient, baseKey As Byte(), readTimeoutMs As Integer) As SecureChannel
        Dim s = c.GetStream()
        s.ReadTimeout = 5000
        s.WriteTimeout = 5000
        Dim nonceR = Crypto.RandomBytes(16)
        Dim hello = Crypto.Concat(Magic, nonceR)
        s.Write(hello, 0, hello.Length)
        Dim resp = ReadExact(s, 16 + 32)
        Dim nonceS(15) As Byte
        Dim proof(31) As Byte
        Buffer.BlockCopy(resp, 0, nonceS, 0, 16)
        Buffer.BlockCopy(resp, 16, proof, 0, 32)
        Dim expected = Crypto.Hmac(baseKey, Crypto.Concat(Crypto.Tag("C"c), nonceR, nonceS))
        If Not Crypto.ConstEq(proof, expected, 32) Then
            Thread.Sleep(1000) ' إبطاء محاولات التخمين
            Try
                s.Write(New Byte() {0}, 0, 1)
            Catch
            End Try
            Throw New AuthException("محاولة اتصال برمز خاطئ")
        End If
        Dim ok = Crypto.Concat(New Byte() {1}, Crypto.Hmac(baseKey, Crypto.Concat(Crypto.Tag("S"c), nonceS, nonceR)))
        s.Write(ok, 0, ok.Length)
        Dim sessKey = Crypto.Hmac(baseKey, Crypto.Concat(Crypto.Tag("K"c), nonceR, nonceS))
        s.ReadTimeout = readTimeoutMs
        Return New SecureChannel(c, sessKey, False)
    End Function
End Class
