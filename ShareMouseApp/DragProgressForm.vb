Option Strict On
Option Explicit On

Imports System.Runtime.InteropServices

''' <summary>نافذة تقدم صغيرة لا تسرق التركيز، تظهر فقط بعد تجاوز النقل ثانية واحدة.</summary>
Friend NotInheritable Class DragProgressForm
    Inherits Form

    Public Event CancelRequested()

    Private ReadOnly lblTitle As Label
    Private ReadOnly lblDetail As Label
    Private ReadOnly pb As ProgressBar
    Private ReadOnly btnCancel As Button
    Private ReadOnly showTimer As System.Windows.Forms.Timer
    Private doneBytes As Long
    Private totalBytes As Long

    Public Sub New()
        FormBorderStyle = FormBorderStyle.None
        ShowInTaskbar = False
        StartPosition = FormStartPosition.Manual
        TopMost = True
        BackColor = Color.FromArgb(15, 23, 42)
        ForeColor = Color.White
        RightToLeft = RightToLeft.Yes
        Font = New Font("Segoe UI", 9.5F)
        Padding = New Padding(14)

        lblTitle = New Label()
        lblTitle.Text = "جاري نقل الملفات..."
        lblTitle.Dock = DockStyle.Top
        lblTitle.Height = 24
        lblTitle.Font = New Font("Segoe UI", 11.0F, FontStyle.Bold)

        pb = New ProgressBar()
        pb.Dock = DockStyle.Top
        pb.Height = 12
        pb.Style = ProgressBarStyle.Continuous
        pb.Margin = New Padding(0, 6, 0, 6)

        lblDetail = New Label()
        lblDetail.Dock = DockStyle.Top
        lblDetail.Height = 22
        lblDetail.ForeColor = Color.FromArgb(203, 213, 225)

        btnCancel = New Button()
        btnCancel.Text = "إلغاء النقل"
        btnCancel.Dock = DockStyle.Bottom
        btnCancel.Height = 32
        btnCancel.FlatStyle = FlatStyle.Flat
        btnCancel.FlatAppearance.BorderSize = 0
        btnCancel.BackColor = Color.FromArgb(220, 38, 38)
        btnCancel.ForeColor = Color.White
        btnCancel.Cursor = Cursors.Hand
        AddHandler btnCancel.Click, Sub(s, e) RaiseEvent CancelRequested()

        Controls.Add(btnCancel)
        Controls.Add(lblDetail)
        Controls.Add(pb)
        Controls.Add(lblTitle)
        ClientSize = New Size(320, 122)

        Dim wa = Screen.PrimaryScreen.WorkingArea
        Location = New Point(wa.Right - Width - 16, wa.Bottom - Height - 16)

        showTimer = New System.Windows.Forms.Timer()
        showTimer.Interval = 1000
        AddHandler showTimer.Tick, Sub(s, e)
                                       showTimer.Stop()
                                       If Not Visible Then Show()
                                   End Sub
    End Sub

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

    Public Sub Arm()
        doneBytes = 0
        totalBytes = 0
        lblTitle.Text = "جاري نقل الملفات..."
        lblDetail.Text = "جاري التحضير..."
        pb.Value = 0
        showTimer.Stop()
        showTimer.Start()
    End Sub

    Public Sub UpdateProgress(done As Long, total As Long, speedText As String)
        doneBytes = done
        totalBytes = total
        Dim pct = If(total <= 0, 0, CInt(Math.Max(0.0, Math.Min(100.0, done * 100.0 / CDbl(total)))))
        pb.Maximum = 100
        pb.Value = pct
        lblDetail.Text = pct.ToString() & "%   " & speedText
    End Sub

    Public Sub Finish()
        showTimer.Stop()
        If Visible Then Hide()
    End Sub

    Protected Overrides Sub OnFormClosing(e As FormClosingEventArgs)
        showTimer.Stop()
        MyBase.OnFormClosing(e)
    End Sub
End Class
