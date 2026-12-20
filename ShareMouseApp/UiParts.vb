Imports System.IO
Imports System.Security.Cryptography
Imports System.Text

''' <summary>الإعدادات المحفوظة في %AppData%\ShareMouse\settings.ini</summary>
Friend NotInheritable Class AppSettings
    Public Role As String = ""          ' "server" | "client" | ""
    Public TargetIP As String = ""      ' (السيرفر) عنوان العميل
    Public PairCode As String = ""      ' (السيرفر) الرمز المُدخل
    Public OwnCode As String = ""       ' (العميل) الرمز الذي يعرضه
    Public Side As Integer = 0
    Public AutoStart As Boolean = False
    Public AllowDragTransfer As Boolean = True
    Public MaxDragGB As Integer = 4
    Public FallbackDir As String = ""

    Private Shared ReadOnly FilePath As String = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ShareMouse", "settings.ini")

    Public Shared Function Load() As AppSettings
        Dim s As New AppSettings()
        Try
            If File.Exists(FilePath) Then
                For Each line In File.ReadAllLines(FilePath, Encoding.UTF8)
                    Dim i = line.IndexOf("="c)
                    If i <= 0 Then Continue For
                    Dim k = line.Substring(0, i).Trim().ToLowerInvariant()
                    Dim v = line.Substring(i + 1).Trim()
                    Select Case k
                        Case "role" : s.Role = v
                        Case "targetip" : s.TargetIP = v
                        Case "paircode" : s.PairCode = v
                        Case "owncode" : s.OwnCode = v
                        Case "side" : Integer.TryParse(v, s.Side)
                        Case "autostart" : s.AutoStart = (v = "1")
                        Case "allowdrag" : s.AllowDragTransfer = (v <> "0")
                        Case "maxdraggb" : Integer.TryParse(v, s.MaxDragGB)
                        Case "fallbackdir" : s.FallbackDir = v
                    End Select
                Next
            End If
        Catch
        End Try
        If s.Side < 0 OrElse s.Side > 3 Then s.Side = 0
        If s.OwnCode = "" Then s.OwnCode = NewCode()
        If s.MaxDragGB < 1 OrElse s.MaxDragGB > 64 Then s.MaxDragGB = 4
        If String.IsNullOrWhiteSpace(s.FallbackDir) Then
            s.FallbackDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "ShareMouse Received")
        End If
        Return s
    End Function

    Public Sub Save()
        Try
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath))
            File.WriteAllLines(FilePath, New String() {
                "role=" & Role, "targetip=" & TargetIP, "paircode=" & PairCode, "owncode=" & OwnCode,
                "side=" & Side, "autostart=" & If(AutoStart, "1", "0"),
                "allowdrag=" & If(AllowDragTransfer, "1", "0"), "maxdraggb=" & MaxDragGB.ToString(),
                "fallbackdir=" & FallbackDir}, Encoding.UTF8)
        Catch
        End Try
    End Sub

    ''' <summary>رمز اقتران عشوائي قوي: XXXX-XXXX</summary>
    Public Shared Function NewCode() As String
        Const chars As String = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"
        Dim b(7) As Byte
        Using r As New RNGCryptoServiceProvider()
            r.GetBytes(b)
        End Using
        Dim sb As New StringBuilder()
        For i = 0 To 7
            If i = 4 Then sb.Append("-"c)
            sb.Append(chars(b(i) Mod 32))
        Next
        Return sb.ToString()
    End Function
End Class

''' <summary>طبقة شبه شفافة فوق الشاشة الرئيسية أثناء التحكم بالعميل: تُخفي المؤشر المحلي وتُعطي إحساساً بصرياً بالوضع.</summary>
Friend NotInheritable Class RemoteOverlay
    Inherits Form

    Public Sub New()
        FormBorderStyle = FormBorderStyle.None
        ShowInTaskbar = False
        StartPosition = FormStartPosition.Manual
        TopMost = True
        BackColor = Color.Black
        Opacity = 0.04
        Cursor = BlankCursor()
    End Sub

    Private Shared Function BlankCursor() As Cursor
        Using bmp As New Bitmap(32, 32, Imaging.PixelFormat.Format32bppArgb)
            Return New Cursor(bmp.GetHicon())
        End Using
    End Function

    Protected Overrides ReadOnly Property ShowWithoutActivation As Boolean
        Get
            Return True
        End Get
    End Property

    Protected Overrides ReadOnly Property CreateParams As CreateParams
        Get
            Dim cp = MyBase.CreateParams
            cp.ExStyle = cp.ExStyle Or &H8000000 Or &H80   ' NOACTIVATE | TOOLWINDOW
            Return cp
        End Get
    End Property

    Public Sub ShowOverlay()
        Bounds = Screen.PrimaryScreen.Bounds
        If Not Visible Then Show()
        Bounds = Screen.PrimaryScreen.Bounds
    End Sub
End Class

''' <summary>شارة صغيرة أعلى الشاشة توضح الحالة (لا تلتقط الماوس).</summary>
Friend NotInheritable Class RemoteBadge
    Inherits Form
    Private ReadOnly lbl As Label

    Public Sub New()
        FormBorderStyle = FormBorderStyle.None
        ShowInTaskbar = False
        StartPosition = FormStartPosition.Manual
        TopMost = True
        BackColor = Color.FromArgb(15, 23, 42)
        Opacity = 0.9
        RightToLeft = RightToLeft.Yes
        lbl = New Label()
        lbl.AutoSize = True
        lbl.ForeColor = Color.White
        lbl.Font = New Font("Segoe UI", 10.5F, FontStyle.Bold)
        lbl.Padding = New Padding(18, 9, 18, 9)
        lbl.Location = New Point(0, 0)
        Controls.Add(lbl)
    End Sub

    Protected Overrides ReadOnly Property ShowWithoutActivation As Boolean
        Get
            Return True
        End Get
    End Property

    Protected Overrides ReadOnly Property CreateParams As CreateParams
        Get
            Dim cp = MyBase.CreateParams
            cp.ExStyle = cp.ExStyle Or &H8000000 Or &H80 Or &H20   ' NOACTIVATE | TOOLWINDOW | TRANSPARENT
            Return cp
        End Get
    End Property

    Public Sub ShowBadge(text As String, accent As Color)
        lbl.Text = text
        lbl.BackColor = accent
        ClientSize = lbl.PreferredSize
        Dim pb = Screen.PrimaryScreen.Bounds
        Location = New Point(pb.Left + (pb.Width - Width) \ 2, pb.Top + 14)
        If Not Visible Then Show()
    End Sub
End Class
