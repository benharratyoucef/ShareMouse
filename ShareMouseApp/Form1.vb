Imports System.Diagnostics
Imports System.IO
Imports System.Net.NetworkInformation
Imports System.Net.Sockets
Imports System.Runtime.InteropServices
Imports System.Text
Imports System.Threading

Public Class Form1
    ' ألوان الهوية
    Private ReadOnly ColHeader As Color = Color.FromArgb(15, 23, 42)
    Private ReadOnly ColServer As Color = Color.FromArgb(37, 99, 235)    ' أزرق = السيرفر (المتحكم)
    Private ReadOnly ColClient As Color = Color.FromArgb(5, 150, 105)    ' أخضر = العميل (المتحكَّم به)
    Private ReadOnly ColBg As Color = Color.FromArgb(248, 250, 252)

    Private dpiScale As Single = 1.0F
    Private contentW As Integer
    Private settings As AppSettings

    Private WithEvents serverEng As SenderEngine
    Private WithEvents clientEng As ReceiverEngine

    Private overlay As RemoteOverlay
    Private badge As RemoteBadge
    Private tray As NotifyIcon
    Private exiting As Boolean
    Private lastClip As String = ""

    ' حالة نقل الملفات
    Private serverStatusText As String = "غير متصل"
    Private serverStatusLevel As Integer = 0
    Private clientStatusText As String = "—"
    Private clientStatusLevel As Integer = 0
    Private clipTimer As System.Windows.Forms.Timer

    ' نقل السحب
    Private chkDragTransfer As CheckBox
    Private nudMaxDragGB As NumericUpDown
    Private txtFallbackDir As TextBox
    Private dragProgress As DragProgressForm
    Private serverEdge As EdgeCatcher
    Private clientEdge As EdgeCatcher
    Private dragOwner As String = ""
    Private dragPendingVirtual As Boolean = False
    Private dragLastTick As Integer
    Private dragLastDone As Long

    ' نسخ ولصق الملفات عبر الحافظة
    Private btnCopyFiles As Button
    Private btnPasteFiles As Button
    Private clipboardMonitorTimer As System.Windows.Forms.Timer
    Private lastClipboardFileCount As Integer = 0

    ' أشرطة تقدم نقل الملفات (السيرفر والعميل)
    Private pbServerFile As ProgressBar
    Private lblServerFile As Label
    Private pbClientFile As ProgressBar
    Private lblClientFile As Label

    ' قياس السرعة (بايت/ثانية) لكل اتجاه
    Private fileLastTick As Integer = Environment.TickCount
    Private fileLastSent As Long = 0
    Private fileLastRecv As Long = 0

    ' الواجهة
    Private pnlHeader As Panel
    Private lblHeaderTitle As Label
    Private lblRoleBadge As Label
    Private pnlMenu As TableLayoutPanel
    Private pnlServer As TableLayoutPanel
    Private pnlClient As TableLayoutPanel

    Private txtTargetIP As TextBox
    Private txtPairCode As TextBox
    Private cmbSide As ComboBox
    Private btnConnect As Button
    Private lblServerStatus As Label
    Private lblLatency As Label

    Private lblMyIP As Label
    Private lblMyCode As Label
    Private lblClientStatus As Label
    Private btnClientToggle As Button
    Private chkAuto As CheckBox

    Private Function S(v As Integer) As Integer
        Return CInt(Math.Round(v * dpiScale))
    End Function

    Public Sub New()
        InitializeComponent()
        Using g = Me.CreateGraphics()
            dpiScale = g.DpiX / 96.0F
        End Using
        settings = AppSettings.Load()
        serverEng = New SenderEngine()
        serverEng.MaxDragBytes = CLng(settings.MaxDragGB) * 1073741824L
        clientEng = New ReceiverEngine()
        clientEng.MaxDragBytes = CLng(settings.MaxDragGB) * 1073741824L
        DragBridge.CleanupOldStaging()
        overlay = New RemoteOverlay()
        badge = New RemoteBadge()
        SetupUI()
        SetupTray()
    End Sub

    ' ====================================================================
    '  بناء الواجهة
    ' ====================================================================
    Private Sub SetupUI()
        Me.Text = "ShareMouse — مشاركة الماوس ولوحة المفاتيح"
        Me.RightToLeft = RightToLeft.Yes
        Me.AutoScaleMode = AutoScaleMode.None
        Me.Font = New Font("Segoe UI", 9.5F)
        Me.BackColor = ColBg
        Me.StartPosition = FormStartPosition.CenterScreen
        Me.FormBorderStyle = FormBorderStyle.FixedSingle
        Me.MaximizeBox = False
        Me.ClientSize = New Size(S(540), S(600))
        contentW = S(540) - S(48) - S(4)

        ' --- الرأس ---
        pnlHeader = New Panel()
        pnlHeader.Dock = DockStyle.Top
        pnlHeader.Height = S(78)
        pnlHeader.BackColor = ColHeader
        lblHeaderTitle = New Label()
        lblHeaderTitle.Text = "ShareMouse"
        lblHeaderTitle.ForeColor = Color.White
        lblHeaderTitle.Font = New Font("Segoe UI", 17.0F, FontStyle.Bold)
        lblHeaderTitle.AutoSize = True
        lblHeaderTitle.RightToLeft = RightToLeft.No
        lblHeaderTitle.Location = New Point(S(24), S(10))
        lblRoleBadge = New Label()
        lblRoleBadge.Text = "اختر دور هذا الجهاز"
        lblRoleBadge.ForeColor = Color.FromArgb(203, 213, 225)
        lblRoleBadge.Font = New Font("Segoe UI", 10.0F, FontStyle.Bold)
        lblRoleBadge.AutoSize = True
        lblRoleBadge.Location = New Point(S(24), S(46))
        pnlHeader.Controls.Add(lblHeaderTitle)
        pnlHeader.Controls.Add(lblRoleBadge)
        ' في وضع RTL الإحداثيات تنعكس تلقائياً (الموقع من اليمين)

        ' --- القائمة ---
        pnlMenu = NewPanel()
        AddRow(pnlMenu, Lbl("ما دور هذا الجهاز؟", True, 13.0F))
        AddRow(pnlMenu, Lbl("استخدم نفس البرنامج على الجهازين، واختر دوراً مختلفاً لكل جهاز.", False, 9.5F, Color.FromArgb(100, 116, 139)))

        Dim bServer = RoleCard("🖥  السيرفر — Server" & vbLf & "الجهاز المتحكم: عليه الماوس ولوحة المفاتيح الحقيقيان", ColServer)
        AddHandler bServer.Click, AddressOf OpenServerMode
        AddRow(pnlMenu, bServer)

        Dim bClient = RoleCard("💻  العميل — Client" & vbLf & "الجهاز المُتحكَّم به: يستقبل الحركة من السيرفر", ColClient)
        AddHandler bClient.Click, AddressOf OpenClientMode
        AddRow(pnlMenu, bClient)

        chkAuto = New CheckBox()
        chkAuto.Text = "تشغيل مع ويندوز وبدء الدور الأخير تلقائياً (في شريط النظام)"
        chkAuto.AutoSize = True
        chkAuto.MaximumSize = New Size(contentW, 0)
        chkAuto.Margin = New Padding(0, S(18), 0, 0)
        chkAuto.Checked = settings.AutoStart
        AddHandler chkAuto.CheckedChanged, AddressOf AutoChanged
        AddRow(pnlMenu, chkAuto)

        chkDragTransfer = New CheckBox()
        chkDragTransfer.Text = "السماح بنقل الملفات بالسحب بين الشاشتين"
        chkDragTransfer.AutoSize = True
        chkDragTransfer.MaximumSize = New Size(contentW, 0)
        chkDragTransfer.Checked = settings.AllowDragTransfer
        AddHandler chkDragTransfer.CheckedChanged, AddressOf DragSettingsChanged
        AddRow(pnlMenu, chkDragTransfer)

        Dim maxPanel As New FlowLayoutPanel()
        maxPanel.FlowDirection = FlowDirection.RightToLeft
        maxPanel.AutoSize = True
        maxPanel.WrapContents = False
        maxPanel.Margin = New Padding(0, 4, 0, 0)
        Dim maxLbl = Lbl("الحد الأقصى للحجم (GB):", True, 9.5F)
        maxLbl.AutoSize = True
        maxLbl.Dock = DockStyle.None
        nudMaxDragGB = New NumericUpDown()
        nudMaxDragGB.Minimum = 1
        nudMaxDragGB.Maximum = 64
        nudMaxDragGB.Value = Math.Max(1, Math.Min(64, settings.MaxDragGB))
        nudMaxDragGB.Width = S(80)
        AddHandler nudMaxDragGB.ValueChanged, AddressOf DragSettingsChanged
        maxPanel.Controls.Add(maxLbl)
        maxPanel.Controls.Add(nudMaxDragGB)
        AddRow(pnlMenu, maxPanel)

        AddRow(pnlMenu, Lbl("مجلد الاستلام الاحتياطي:", True))
        txtFallbackDir = Txt()
        txtFallbackDir.Text = settings.FallbackDir
        txtFallbackDir.AllowDrop = False
        AddHandler txtFallbackDir.Leave, AddressOf DragSettingsChanged
        AddRow(pnlMenu, txtFallbackDir)

        AddRow(pnlMenu, Lbl("تنبيه: الإفلات داخل برنامج يعمل كمسؤول يحتاج تشغيل ShareMouse كمسؤول أيضاً (UIPI).",
                            False, 8.5F, Color.FromArgb(220, 38, 38)))
        Dim btnVirtualTest = GhostButton("🧪 ابدأ سحب ملفات تجريبي")
        AddHandler btnVirtualTest.Click, AddressOf ManualVirtualDragTest
        AddRow(pnlMenu, btnVirtualTest)

        ' --- لوحة السيرفر ---
        pnlServer = NewPanel()
        pnlServer.Visible = False
        AddRow(pnlServer, Lbl("عنوان IP جهاز العميل", True))
        txtTargetIP = Txt()
        txtTargetIP.Text = settings.TargetIP
        AddRow(pnlServer, txtTargetIP)
        AddRow(pnlServer, Lbl("رمز الاقتران (يظهر على شاشة العميل)", True))
        txtPairCode = Txt()
        txtPairCode.Text = settings.PairCode
        txtPairCode.CharacterCasing = CharacterCasing.Upper
        AddRow(pnlServer, txtPairCode)
        AddRow(pnlServer, Lbl("مكان العميل بالنسبة للسيرفر", True))
        cmbSide = New ComboBox()
        cmbSide.DropDownStyle = ComboBoxStyle.DropDownList
        cmbSide.Items.AddRange(New Object() {"على اليمين", "على اليسار", "في الأعلى", "في الأسفل"})
        cmbSide.SelectedIndex = settings.Side
        cmbSide.Dock = DockStyle.Fill
        cmbSide.Font = New Font("Segoe UI", 11.0F)
        cmbSide.Margin = New Padding(0, 0, 0, S(4))
        AddRow(pnlServer, cmbSide)
        btnConnect = PrimaryButton("اتصال وتفعيل العبور", ColServer, 46)
        AddHandler btnConnect.Click, AddressOf ToggleServer
        AddRow(pnlServer, btnConnect)
        btnCopyFiles = PrimaryButton("📋 نسخ الملفات من الحافظة وإرسالها", ColServer, 40)
        AddHandler btnCopyFiles.Click, AddressOf CopyFilesFromClipboard
        AddRow(pnlServer, btnCopyFiles)
        lblServerStatus = StatusPill()
        AddRow(pnlServer, lblServerStatus)
        pbServerFile = FileProgressBar()
        AddRow(pnlServer, pbServerFile)
        lblServerFile = Lbl("", False, 8.5F, Color.FromArgb(100, 116, 139))
        AddRow(pnlServer, lblServerFile)
        lblLatency = Lbl("", False, 9.0F, Color.FromArgb(100, 116, 139))
        AddRow(pnlServer, lblLatency)
        AddRow(pnlServer, Lbl("العبور: حرّك الماوس إلى حافة الشاشة نحو العميل." & vbCrLf &
                              "العودة: حرّك الماوس إلى الحافة المقابلة في شاشة العميل." & vbCrLf &
                              "للطوارئ فقط: Scroll Lock.", False, 9.0F, Color.FromArgb(100, 116, 139)))
        Dim back1 = GhostButton("→ رجوع")
        AddHandler back1.Click, AddressOf GoBack
        AddRow(pnlServer, back1)

        ' --- لوحة العميل ---
        pnlClient = NewPanel()
        pnlClient.Visible = False
        AddRow(pnlClient, Lbl("عنوان IP هذا الجهاز (أدخله في السيرفر)", True))
        lblMyIP = Lbl("...", True, 17.0F, ColClient)
        lblMyIP.RightToLeft = RightToLeft.No
        lblMyIP.TextAlign = ContentAlignment.MiddleCenter
        AddRow(pnlClient, lblMyIP)
        AddRow(pnlClient, Lbl("رمز الاقتران", True))
        lblMyCode = Lbl("", True, 22.0F, ColHeader)
        lblMyCode.RightToLeft = RightToLeft.No
        lblMyCode.TextAlign = ContentAlignment.MiddleCenter
        lblMyCode.Font = New Font("Consolas", 22.0F, FontStyle.Bold)
        AddRow(pnlClient, lblMyCode)
        Dim btnNewCode = GhostButton("🔄 رمز جديد")
        AddHandler btnNewCode.Click, AddressOf NewCodeClick
        AddRow(pnlClient, btnNewCode)
        lblClientStatus = StatusPill()
        AddRow(pnlClient, lblClientStatus)
        pbClientFile = FileProgressBar()
        AddRow(pnlClient, pbClientFile)
        lblClientFile = Lbl("", False, 8.5F, Color.FromArgb(100, 116, 139))
        AddRow(pnlClient, lblClientFile)
        btnClientToggle = PrimaryButton("إيقاف الاستقبال", ColClient, 46)
        AddHandler btnClientToggle.Click, AddressOf ToggleClient
        AddRow(pnlClient, btnClientToggle)
        btnPasteFiles = PrimaryButton("📋 لصق الملفات المستلمة في المجلد الحالي", ColClient, 40)
        AddHandler btnPasteFiles.Click, AddressOf PasteFilesToClipboard
        AddRow(pnlClient, btnPasteFiles)
        Dim back2 = GhostButton("→ رجوع")
        AddHandler back2.Click, AddressOf GoBack
        AddRow(pnlClient, back2)

        Me.Controls.Add(pnlMenu)
        Me.Controls.Add(pnlServer)
        Me.Controls.Add(pnlClient)
        Me.Controls.Add(pnlHeader)
        EnableFileDrop()
    End Sub

    Private Function NewPanel() As TableLayoutPanel
        Dim t As New TableLayoutPanel()
        t.Dock = DockStyle.Fill
        t.ColumnCount = 1
        t.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100.0F))
        t.Padding = New Padding(S(24), S(16), S(24), S(16))
        t.BackColor = ColBg
        t.AutoScroll = True
        Return t
    End Function

    Private Sub AddRow(t As TableLayoutPanel, c As Control)
        t.RowStyles.Add(New RowStyle(SizeType.AutoSize))
        t.RowCount = t.RowStyles.Count
        t.Controls.Add(c, 0, t.RowStyles.Count - 1)
    End Sub

    Private Function Lbl(text As String, Optional bold As Boolean = False, Optional size As Single = 10.0F,
                         Optional color As Color = Nothing) As Label
        Dim l As New Label()
        l.Text = text
        l.AutoSize = True
        l.MaximumSize = New Size(contentW, 0)
        l.Dock = DockStyle.Fill
        l.Font = New Font("Segoe UI", size, If(bold, FontStyle.Bold, FontStyle.Regular))
        l.ForeColor = If(color.IsEmpty, Color.FromArgb(30, 41, 59), color)
        l.Margin = New Padding(0, S(8), 0, S(4))
        Return l
    End Function

    Private Function Txt() As TextBox
        Dim t As New TextBox()
        t.Dock = DockStyle.Fill
        t.Font = New Font("Segoe UI", 13.0F)
        t.RightToLeft = RightToLeft.No
        t.TextAlign = HorizontalAlignment.Left
        t.BorderStyle = BorderStyle.FixedSingle
        t.Margin = New Padding(0, 0, 0, S(4))
        Return t
    End Function

    Private Function StatusPill() As Label
        Dim l As New Label()
        l.AutoSize = False
        l.Dock = DockStyle.Fill
        l.Height = S(42)
        l.MinimumSize = New Size(0, S(42))
        l.TextAlign = ContentAlignment.MiddleCenter
        l.Font = New Font("Segoe UI", 10.0F, FontStyle.Bold)
        l.Margin = New Padding(0, S(10), 0, S(4))
        l.Text = "—"
        ApplyStatus(l, "—", 0)
        Return l
    End Function

    Private Function FileProgressBar() As ProgressBar
        Dim p As New ProgressBar()
        p.Dock = DockStyle.Fill
        p.Height = S(14)
        p.Style = ProgressBarStyle.Blocks
        p.Margin = New Padding(0, 2, 0, 6)
        p.Visible = False
        Return p
    End Function

    Private Function PrimaryButton(text As String, col As Color, h As Integer) As Button
        Dim b As New Button()
        b.Text = text
        b.Dock = DockStyle.Fill
        b.MinimumSize = New Size(0, S(h))
        b.Height = S(h)
        b.FlatStyle = FlatStyle.Flat
        b.FlatAppearance.BorderSize = 0
        b.BackColor = col
        b.ForeColor = Color.White
        b.Font = New Font("Segoe UI", 11.0F, FontStyle.Bold)
        b.Cursor = Cursors.Hand
        b.Margin = New Padding(0, S(10), 0, S(4))
        Return b
    End Function

    Private Function GhostButton(text As String) As Button
        Dim b As New Button()
        b.Text = text
        b.Dock = DockStyle.Fill
        b.MinimumSize = New Size(0, S(36))
        b.Height = S(36)
        b.FlatStyle = FlatStyle.Flat
        b.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225)
        b.BackColor = Color.White
        b.ForeColor = Color.FromArgb(51, 65, 85)
        b.Font = New Font("Segoe UI", 10.0F)
        b.Cursor = Cursors.Hand
        b.Margin = New Padding(0, S(8), 0, 0)
        Return b
    End Function

    Private Function RoleCard(text As String, col As Color) As Button
        Dim b As New Button()
        b.Text = text
        b.Dock = DockStyle.Fill
        b.MinimumSize = New Size(0, S(86))
        b.Height = S(86)
        b.FlatStyle = FlatStyle.Flat
        b.FlatAppearance.BorderSize = 0
        b.BackColor = col
        b.ForeColor = Color.White
        b.Font = New Font("Segoe UI", 11.5F, FontStyle.Bold)
        b.TextAlign = ContentAlignment.MiddleCenter
        b.Cursor = Cursors.Hand
        b.Margin = New Padding(0, S(14), 0, 0)
        Return b
    End Function

    Private Sub ApplyStatus(l As Label, text As String, level As Integer)
        l.Text = text
        Select Case level
            Case 1
                l.BackColor = Color.FromArgb(220, 252, 231)
                l.ForeColor = Color.FromArgb(22, 101, 52)
            Case 2
                l.BackColor = Color.FromArgb(254, 226, 226)
                l.ForeColor = Color.FromArgb(153, 27, 27)
            Case Else
                l.BackColor = Color.FromArgb(226, 232, 240)
                l.ForeColor = Color.FromArgb(51, 65, 85)
        End Select
    End Sub

    Private Sub SetRoleBadge(text As String, col As Color)
        lblRoleBadge.Text = text
        lblRoleBadge.ForeColor = col
    End Sub

    ' ====================================================================
    '  شريط النظام
    ' ====================================================================
    Private Sub SetupTray()
        tray = New NotifyIcon()
        Try
            tray.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath)
        Catch
            tray.Icon = SystemIcons.Application
        End Try
        tray.Text = "ShareMouse"
        Dim menu As New ContextMenuStrip()
        menu.Items.Add("فتح النافذة", Nothing, Sub(s, e) ShowFromTray())
        menu.Items.Add("-")
        menu.Items.Add("خروج", Nothing, Sub(s, e) ExitApp())
        tray.ContextMenuStrip = menu
        AddHandler tray.DoubleClick, Sub(s, e) ShowFromTray()
        tray.Visible = True

        ' مؤقت احتياطي لمزامنة الحافظة (يعمل فعلياً فقط أثناء الاتصال)
        clipTimer = New System.Windows.Forms.Timer()
        clipTimer.Interval = 500
        AddHandler clipTimer.Tick, Sub(s, e) SyncClipboardFromLocal()
        clipTimer.Start()
    End Sub

    Private Sub ShowFromTray()
        Me.Show()
        Me.ShowInTaskbar = True
        Me.WindowState = FormWindowState.Normal
        Me.Activate()
    End Sub

    Private Sub HideToTray()
        Me.Hide()
        Me.ShowInTaskbar = False
    End Sub

    Private Sub ExitApp()
        exiting = True
        Me.Close()
    End Sub

    ' ====================================================================
    '  دورة حياة النافذة
    ' ====================================================================
    Private Sub Form1_Load(sender As Object, e As EventArgs) Handles MyBase.Load
        Dim auto As Boolean = Array.IndexOf(Environment.GetCommandLineArgs(), "/auto") >= 0
        If settings.AutoStart AndAlso auto Then
            If settings.Role = "client" Then
                OpenClientMode(Nothing, EventArgs.Empty)
            ElseIf settings.Role = "server" AndAlso settings.TargetIP <> "" AndAlso settings.PairCode <> "" Then
                OpenServerMode(Nothing, EventArgs.Empty)
                ToggleServer(Nothing, EventArgs.Empty)
            End If
        End If
    End Sub

    Private Sub Form1_Shown(sender As Object, e As EventArgs) Handles MyBase.Shown
        Dim auto As Boolean = Array.IndexOf(Environment.GetCommandLineArgs(), "/auto") >= 0
        If settings.AutoStart AndAlso auto AndAlso settings.Role <> "" Then
            BeginInvoke(DirectCast(Sub() HideToTray(), Action))
        End If
    End Sub

    Private Sub Form1_FormClosing(sender As Object, e As FormClosingEventArgs) Handles MyBase.FormClosing
        If Not exiting AndAlso e.CloseReason = CloseReason.UserClosing AndAlso (serverEng.IsRunning OrElse clientEng.IsRunning) Then
            e.Cancel = True
            HideToTray()
            tray.ShowBalloonTip(2500, "ShareMouse", "البرنامج يعمل في الخلفية. للخروج: انقر بزر الفأرة الأيمن على الأيقونة.", ToolTipIcon.Info)
            Return
        End If
        Try
            If clipTimer IsNot Nothing Then
                clipTimer.Stop()
                clipTimer.Dispose()
            End If
            serverEng.StopAll()
            clientEng.StopAll()
            overlay.Close()
            badge.Close()
            If dragProgress IsNot Nothing Then dragProgress.Close()
            tray.Visible = False
            tray.Dispose()
        Catch ex As Exception
            Debug.WriteLine(ex.Message)
        End Try
    End Sub

    ' ====================================================================
    '  التنقل بين الأوضاع
    ' ====================================================================
    Private Sub OpenServerMode(sender As Object, e As EventArgs)
        settings.Role = "server"
        settings.Save()
        pnlMenu.Visible = False
        pnlClient.Visible = False
        pnlServer.Visible = True
        SetRoleBadge("🖥  هذا الجهاز: السيرفر (المتحكم)", Color.FromArgb(147, 197, 253))
        If Not serverEng.IsRunning Then
            serverStatusText = "غير متصل"
            serverStatusLevel = 0
            ApplyStatus(lblServerStatus, serverStatusText, serverStatusLevel)
        End If
    End Sub

    Private Sub OpenClientMode(sender As Object, e As EventArgs)
        settings.Role = "client"
        settings.Save()
        pnlMenu.Visible = False
        pnlServer.Visible = False
        pnlClient.Visible = True
        SetRoleBadge("💻  هذا الجهاز: العميل (المُتحكَّم به)", Color.FromArgb(110, 231, 183))
        lblMyIP.Text = GetLocalIPs()
        lblMyCode.Text = settings.OwnCode
        StartClient()
    End Sub

    Private Sub GoBack(sender As Object, e As EventArgs)
        If serverEdge IsNot Nothing Then serverEdge.StopWatcher()
        If clientEdge IsNot Nothing Then clientEdge.StopWatcher()
        serverEng.StopAll()
        clientEng.StopAll()
        btnConnect.Text = "اتصال وتفعيل العبور"
        btnClientToggle.Text = "تشغيل الاستقبال"
        pnlServer.Visible = False
        pnlClient.Visible = False
        pnlMenu.Visible = True
        SetRoleBadge("اختر دور هذا الجهاز", Color.FromArgb(203, 213, 225))
    End Sub

    Private Sub AutoChanged(sender As Object, e As EventArgs)
        settings.AutoStart = chkAuto.Checked
        settings.Save()
        Try
            Using key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey("Software\Microsoft\Windows\CurrentVersion\Run", True)
                If chkAuto.Checked Then
                    key.SetValue("ShareMouse", """" & Application.ExecutablePath & """ /auto")
                Else
                    key.DeleteValue("ShareMouse", False)
                End If
            End Using
        Catch
        End Try
    End Sub

    Private Sub DragSettingsChanged(sender As Object, e As EventArgs)
        settings.AllowDragTransfer = chkDragTransfer.Checked
        settings.MaxDragGB = CInt(nudMaxDragGB.Value)
        If Not String.IsNullOrWhiteSpace(txtFallbackDir.Text) Then settings.FallbackDir = txtFallbackDir.Text.Trim()
        settings.Save()
        serverEng.MaxDragBytes = CLng(settings.MaxDragGB) * 1073741824L
        clientEng.MaxDragBytes = serverEng.MaxDragBytes
    End Sub

    ' ====================================================================
    '  نقل السحب: تقدم / استلام احتياطي / إلغاء
    ' ====================================================================
    Private Sub EnsureDragProgress(owner As String)
        If dragProgress Is Nothing OrElse dragProgress.IsDisposed Then
            dragProgress = New DragProgressForm()
            AddHandler dragProgress.CancelRequested, Sub()
                                                         If dragOwner = "server" Then
                                                             serverEng.CancelDrag()
                                                         ElseIf dragOwner = "client" Then
                                                             clientEng.CancelDrag()
                                                         End If
                                                     End Sub
        End If
        dragOwner = owner
        dragLastTick = Environment.TickCount
        dragLastDone = 0
        dragProgress.Arm()
    End Sub

    Private Sub OnDragProgress(owner As String, name As String, done As Long, total As Long)
        UiPost(Sub()
                   If dragProgress Is Nothing Then EnsureDragProgress(owner)
                   Dim now = Environment.TickCount
                   Dim speed As String = "قياس السرعة..."
                   If now - dragLastTick >= 250 Then
                       Dim delta = Math.Max(0L, done - dragLastDone)
                       Dim bps = delta * 1000.0 / Math.Max(1, now - dragLastTick)
                       speed = If(bps >= 1048576, (bps / 1048576.0).ToString("0.0") & " MB/s",
                                  (bps / 1024.0).ToString("0") & " KB/s")
                       dragLastTick = now
                       dragLastDone = done
                   End If
                   dragProgress.UpdateProgress(done, total, speed)
               End Sub)
    End Sub

    Private Sub OnDragCompleted(stagingDir As String)
        UiPost(Sub()
                   If dragProgress IsNot Nothing Then dragProgress.Finish()
                   If stagingDir Is Nothing OrElse Not Directory.Exists(stagingDir) Then
                       Notify("✅ اكتمل نقل الملفات إلى الجهاز الآخر.", ToolTipIcon.Info)
                       Return
                   End If
                   ' سحب وهمي مرئي so المستخدم ينقل الملف إلى المكان الذي يريده على الجهاز الثاني.
                   StartVirtualFrom(stagingDir)
               End Sub)
    End Sub

    Private Sub StartVirtualFrom(stagingDir As String)
        Dim paths As New List(Of String)()
        Try
            paths.AddRange(Directory.GetFileSystemEntries(stagingDir))
        Catch ex As Exception
            Notify("❌ تعذر قراءة الملفات المستلمة: " & ex.Message, ToolTipIcon.Warning)
            Return
        End Try
        If paths.Count = 0 Then
            SaveToFallback(stagingDir)
            Return
        End If
        VirtualDrag.Begin(paths.ToArray(),
                          Sub(effect)
                              UiPost(Sub()
                                         If effect = DragDropEffects.None Then
                                             SaveToFallback(stagingDir)
                                             Notify("ℹ️ لم يُفلت الملف في هدف؛ حُفظ في مجلد الاستلام الاحتياطي.", ToolTipIcon.Info)
                                         Else
                                             Notify("✅ أُفلت الملف في المكان الذي اخترته.", ToolTipIcon.Info)
                                         End If
                                     End Sub)
                          End Sub)
    End Sub

    Private Sub SaveToFallback(stagingDir As String)
        Try
            Dim n = DragBridge.CopyToFallback(stagingDir, settings.FallbackDir)
            Notify("✅ استُلمت " & n.ToString() & " ملف في: " & settings.FallbackDir, ToolTipIcon.Info)
        Catch ex As Exception
            Notify("❌ فشل الحفظ في مجلد الاستلام: " & ex.Message, ToolTipIcon.Warning)
        End Try
    End Sub

    Private Sub ManualVirtualDragTest(sender As Object, e As EventArgs)
        Try
            Dim dir = Path.Combine(DragBridge.StagingRoot, "manual-test-" & Guid.NewGuid().ToString("N").Substring(0, 8))
            Directory.CreateDirectory(dir)
            File.WriteAllText(Path.Combine(dir, "sharemouse-test.txt"), "ShareMouse drag test")
            VirtualDrag.Begin(New String() {Path.Combine(dir, "sharemouse-test.txt")},
                              Sub(effect)
                                  UiPost(Sub() Notify("🧪 نتيجة السحب التجريبي: " & effect.ToString(), ToolTipIcon.Info))
                              End Sub)
        Catch ex As Exception
            Notify("❌ فشل اختبار السحب: " & ex.Message, ToolTipIcon.Warning)
        End Try
    End Sub

    Private Sub OnDragFailed(reason As String)
        UiPost(Sub()
                   If dragProgress IsNot Nothing Then dragProgress.Finish()
                   Notify("❌ فشل نقل السحب: " & reason, ToolTipIcon.Warning)
               End Sub)
    End Sub

    Private Sub serverEng_DragProgress(name As String, done As Long, total As Long) Handles serverEng.DragProgress
        OnDragProgress("server", name, done, total)
    End Sub

    Private Sub serverEng_DragCompleted(stagingDir As String) Handles serverEng.DragCompleted
        OnDragCompleted(stagingDir)
    End Sub

    Private Sub serverEng_DragFailed(reason As String) Handles serverEng.DragFailed
        OnDragFailed(reason)
    End Sub

    Private Sub serverEng_DragBegin(id As Integer, count As Integer, totalBytes As Long, side As ScreenSide, ratio As Double) Handles serverEng.DragBegin
        dragPendingVirtual = True
        EnsureDragProgress("server")
    End Sub

    Private Sub clientEng_DragProgress(name As String, done As Long, total As Long) Handles clientEng.DragProgress
        OnDragProgress("client", name, done, total)
    End Sub

    Private Sub clientEng_DragCompleted(stagingDir As String) Handles clientEng.DragCompleted
        OnDragCompleted(stagingDir)
    End Sub

    Private Sub clientEng_DragFailed(reason As String) Handles clientEng.DragFailed
        OnDragFailed(reason)
    End Sub

    Private Sub clientEng_DragBegin(id As Integer, count As Integer, totalBytes As Long, side As ScreenSide, ratio As Double) Handles clientEng.DragBegin
        dragPendingVirtual = True
        EnsureDragProgress("client")
    End Sub

    ' ====================================================================
    '  نسخ ولصق الملفات عبر الحافظة
    ' ====================================================================
    Private Sub CopyFilesFromClipboard(sender As Object, e As EventArgs)
        If Not settings.AllowDragTransfer Then
            Notify("⚠️ نقل الملفات معطل.", ToolTipIcon.Warning)
            Return
        End If
        If Not serverEng.IsConnected Then
            Notify("❌ غير متصل بالجهاز الثاني.", ToolTipIcon.Warning)
            Return
        End If
        Try
            Dim files = Clipboard.GetFileDropList()
            If files Is Nothing OrElse files.Count = 0 Then
                Notify("ℹ️ لا توجد ملفات في الحافظة.", ToolTipIcon.Info)
                Return
            End If
            Dim paths As New List(Of String)()
            For Each p In files
                If System.IO.File.Exists(p) OrElse Directory.Exists(p) Then paths.Add(p)
            Next
            If paths.Count = 0 Then
                Notify("ℹ️ لا توجد ملفات صالحة في الحافظة.", ToolTipIcon.Info)
                Return
            End If
            serverEng.SendClipboardFiles(paths.ToArray())
            Notify("📤 جاري إرسال " & paths.Count.ToString() & " ملف إلى الجهاز الثاني.", ToolTipIcon.Info)
        Catch ex As Exception
            Notify("❌ فشل نسخ الملفات: " & ex.Message, ToolTipIcon.Warning)
        End Try
    End Sub

    Private Sub PasteFilesToClipboard(sender As Object, e As EventArgs)
        If Not settings.AllowDragTransfer Then
            Notify("⚠️ نقل الملفات معطل.", ToolTipIcon.Warning)
            Return
        End If
        If Not clientEng.IsConnected Then
            Notify("❌ غير متصل بالجهاز الثاني.", ToolTipIcon.Warning)
            Return
        End If
        Try
            Clipboard.Clear()
            Notify("📋 تم مسح الحافظة. اسحب ملفات إلى الحافة لتشغيل السحب والإفلات، أو استخدم زر لصق لجلب ملفات من الجهاز الأول.", ToolTipIcon.Info)
        Catch ex As Exception
            Notify("❌ فشل مسح الحافظة: " & ex.Message, ToolTipIcon.Warning)
        End Try
    End Sub

    Private Sub serverEng_ClipboardFilesCopied(paths As String()) Handles serverEng.ClipboardFilesCopied
        Notify("📋 تم نسخ " & paths.Length.ToString() & " ملف من الحافظة للإرسال.", ToolTipIcon.Info)
    End Sub

    Private Sub clientEng_ClipboardFilesReceived(paths As String(), stagingDir As String) Handles clientEng.ClipboardFilesReceived
        UiPost(Sub()
                   Notify("📥 استلمت " & paths.Length.ToString() & " ملف من الجهاز الأول.", ToolTipIcon.Info)
                   Dim n = DragBridge.CopyToFallback(stagingDir, settings.FallbackDir)
                   Notify("✅ حُفظت " & n.ToString() & " ملف في: " & settings.FallbackDir, ToolTipIcon.Info)
               End Sub)
    End Sub

    ' ====================================================================
    '  السيرفر
    ' ====================================================================
    Private Sub ToggleServer(sender As Object, e As EventArgs)
        If serverEng.IsRunning Then
            If serverEdge IsNot Nothing Then serverEdge.StopWatcher()
            serverEng.StopAll()
            btnConnect.Text = "اتصال وتفعيل العبور"
            Return
        End If
        Dim ipText = txtTargetIP.Text.Trim()
        Dim parsed As System.Net.IPAddress = Nothing
        If Not System.Net.IPAddress.TryParse(ipText, parsed) Then
            MessageBox.Show("أدخل عنوان IP صحيحاً لجهاز العميل (مثال: 192.168.1.20).", "ShareMouse", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If
        Dim code = txtPairCode.Text.Trim()
        If code.Replace("-", "").Replace(" ", "").Length < 8 Then
            MessageBox.Show("أدخل رمز الاقتران المعروض على شاشة العميل (8 أحرف).", "ShareMouse", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If
        settings.TargetIP = ipText
        settings.PairCode = code
        settings.Side = cmbSide.SelectedIndex
        settings.Role = "server"
        settings.Save()
        btnConnect.Text = "إيقاف"
        serverEng.Start(ipText, code, CType(cmbSide.SelectedIndex, ScreenSide))
        If serverEdge IsNot Nothing Then serverEdge.Dispose()
        serverEdge = New EdgeCatcher(CType(cmbSide.SelectedIndex, ScreenSide))
        AddHandler serverEdge.FilesCaptured, AddressOf serverEdge_FilesCaptured
        serverEdge.StartWatcher()
    End Sub

    Private Sub serverEdge_FilesCaptured(paths As String(), side As ScreenSide, ratio As Double)
        If Not settings.AllowDragTransfer Then Return
        serverEng.BeginDragTransfer(paths, side, ratio)
    End Sub

    Private Sub serverEng_StatusChanged(text As String, level As Integer) Handles serverEng.StatusChanged
        serverStatusText = text
        serverStatusLevel = level
        UiPost(Sub() ApplyStatus(lblServerStatus, text, level))
    End Sub

    Private Sub serverEng_LatencyChanged(ms As Integer) Handles serverEng.LatencyChanged
        UiPost(Sub() lblLatency.Text = "زمن الاستجابة: " & ms & " ms")
    End Sub

    Private Sub serverEng_Stopped() Handles serverEng.Stopped
        UiPost(Sub() btnConnect.Text = "اتصال وتفعيل العبور")
    End Sub

    Private Sub serverEng_RemoteChanged(active As Boolean) Handles serverEng.RemoteChanged
        UiPost(Sub()
                   If active Then
                       overlay.ShowOverlay()
                       badge.ShowBadge("🎮  تتحكم الآن بالعميل — للعودة: حرّك الماوس إلى الحافة المقابلة هناك", ColServer)
                       tray.Text = "ShareMouse — التحكم بالعميل"
                   Else
                       badge.Hide()
                       overlay.Hide()
                       tray.Text = "ShareMouse"
                   End If
               End Sub)
    End Sub

    Private Sub serverEng_ClipboardRequested() Handles serverEng.ClipboardRequested
        UiPost(Sub()
                   Dim t = ReadLocalClipboard()
                   If t IsNot Nothing Then serverEng.SendClipboard(t)
               End Sub)
    End Sub

    Private Sub serverEng_ClipboardReceived(text As String) Handles serverEng.ClipboardReceived
        UiPost(Sub() WriteLocalClipboard(text))
    End Sub

    ' ====================================================================
    '  العميل
    ' ====================================================================
    Private Sub StartClient()
        EnsureFirewall()
        clientEng.Start(settings.OwnCode)
        btnClientToggle.Text = "إيقاف الاستقبال"
    End Sub

    Private Sub ToggleClient(sender As Object, e As EventArgs)
        If clientEng.IsRunning Then
            clientEng.StopAll()
            btnClientToggle.Text = "تشغيل الاستقبال"
        Else
            StartClient()
        End If
    End Sub

    Private Sub NewCodeClick(sender As Object, e As EventArgs)
        If MessageBox.Show("سيتوقف الاتصال الحالي وعليك إدخال الرمز الجديد في السيرفر. متابعة؟", "رمز جديد",
                           MessageBoxButtons.YesNo, MessageBoxIcon.Question) <> DialogResult.Yes Then Return
        settings.OwnCode = AppSettings.NewCode()
        settings.Save()
        lblMyCode.Text = settings.OwnCode
        clientEng.StopAll()
        StartClient()
    End Sub

    Private Sub clientEng_StatusChanged(text As String, level As Integer) Handles clientEng.StatusChanged
        clientStatusText = text
        clientStatusLevel = level
        UiPost(Sub() ApplyStatus(lblClientStatus, text, level))
    End Sub

    Private Sub clientEng_Stopped() Handles clientEng.Stopped
        UiPost(Sub() btnClientToggle.Text = "تشغيل الاستقبال")
    End Sub

    Private Sub clientEng_ActiveChanged(active As Boolean) Handles clientEng.ActiveChanged
        UiPost(Sub()
                   If active Then
                       badge.ShowBadge("🖱  يتم التحكم بهذا الجهاز من السيرفر", ColClient)
                       If clientEdge IsNot Nothing Then
                           clientEdge.StopWatcher()
                           clientEdge.Dispose()
                       End If
                       clientEdge = New EdgeCatcher(clientEng.ReturnEdgeSide)
                       AddHandler clientEdge.FilesCaptured, AddressOf clientEdge_FilesCaptured
                       clientEdge.StartWatcher()
                   Else
                       badge.Hide()
                       If clientEdge IsNot Nothing Then clientEdge.StopWatcher()
                   End If
               End Sub)
    End Sub

    Private Sub clientEdge_FilesCaptured(paths As String(), side As ScreenSide, ratio As Double)
        If Not settings.AllowDragTransfer Then Return
        clientEng.BeginDragTransfer(paths, side, ratio)
    End Sub

    Private Sub clientEng_ClipboardRequested() Handles clientEng.ClipboardRequested
        UiPost(Sub()
                   Dim t = ReadLocalClipboard()
                   If t IsNot Nothing Then clientEng.SendClipboard(t)
               End Sub)
    End Sub

    Private Sub clientEng_ClipboardReceived(text As String) Handles clientEng.ClipboardReceived
        UiPost(Sub() WriteLocalClipboard(text))
    End Sub

    ' ====================================================================
    '  مزامنة الحافظة (نص فقط) في الاتجاهين — فورية عبر WM_CLIPBOARDUPDATE
    ' ====================================================================
    Protected Overrides Sub OnHandleCreated(e As EventArgs)
        MyBase.OnHandleCreated(e)
        Try
            If Not Native.AddClipboardFormatListener(Me.Handle) Then
                Debug.WriteLine("AddClipboardFormatListener failed: " & Marshal.GetLastWin32Error())
            End If
        Catch ex As Exception
            Debug.WriteLine(ex.Message)
        End Try
    End Sub

    Protected Overrides Sub OnHandleDestroyed(e As EventArgs)
        Try
            Native.RemoveClipboardFormatListener(Me.Handle)
        Catch ex As Exception
            Debug.WriteLine(ex.Message)
        End Try
        MyBase.OnHandleDestroyed(e)
    End Sub

    Protected Overrides Sub WndProc(ByRef m As Message)
        MyBase.WndProc(m)
        If m.Msg = Native.WM_CLIPBOARDUPDATE Then SyncClipboardFromLocal()
    End Sub

    ''' <summary>عند تغيّر الحافظة محلياً: أرسل النص للجهاز الآخر إن كان الاتصال قائماً.</summary>
    Private Sub SyncClipboardFromLocal()
        Try
            If serverEng IsNot Nothing AndAlso serverEng.IsRunning AndAlso serverEng.IsConnected Then
                Dim t = ReadLocalClipboard()
                If t IsNot Nothing Then serverEng.SendClipboard(t)
            ElseIf clientEng IsNot Nothing AndAlso clientEng.IsRunning AndAlso clientEng.IsConnected Then
                Dim t = ReadLocalClipboard()
                If t IsNot Nothing Then clientEng.SendClipboard(t)
            End If
        Catch ex As Exception
            Debug.WriteLine(ex.Message)
        End Try
    End Sub

    ' ====================================================================
    '  أدوات مساعدة
    ' ====================================================================
    Private Sub UiPost(a As Action)
        Try
            If IsHandleCreated AndAlso Not IsDisposed Then BeginInvoke(a)
        Catch
        End Try
    End Sub

    Private Function ReadLocalClipboard() As String
        Try
            If Clipboard.ContainsText() Then
                Dim t = Clipboard.GetText()
                If Not String.IsNullOrEmpty(t) AndAlso t <> lastClip Then
                    lastClip = t
                    Return t
                End If
            End If
        Catch
        End Try
        Return Nothing
    End Function

    Private Sub WriteLocalClipboard(text As String)
        Try
            lastClip = text
            Clipboard.SetText(text)
        Catch
        End Try
    End Sub

    ' ====================================================================
    '  نقل الملفات بالسحب والإفلات
    ' ====================================================================
    Private Sub EnableFileDrop()
        Me.AllowDrop = True
        AddHandler Me.DragEnter, AddressOf OnFileDragEnter
        AddHandler Me.DragDrop, AddressOf OnFileDragDrop
        Dim all As New List(Of Control)()
        CollectControls(Me, all)
        For Each c In all
            If TypeOf c Is TextBoxBase OrElse TypeOf c Is ComboBox Then Continue For
            c.AllowDrop = True
            AddHandler c.DragEnter, AddressOf OnFileDragEnter
            AddHandler c.DragDrop, AddressOf OnFileDragDrop
        Next
    End Sub

    Private Sub CollectControls(parent As Control, list As List(Of Control))
        For Each c As Control In parent.Controls
            list.Add(c)
            CollectControls(c, list)
        Next
    End Sub

    Private Sub OnFileDragEnter(sender As Object, e As DragEventArgs)
        If e.Data IsNot Nothing AndAlso e.Data.GetDataPresent(DataFormats.FileDrop) Then
            e.Effect = DragDropEffects.Copy
        Else
            e.Effect = DragDropEffects.None
        End If
    End Sub

    Private Sub OnFileDragDrop(sender As Object, e As DragEventArgs)
        If e.Data Is Nothing OrElse Not e.Data.GetDataPresent(DataFormats.FileDrop) Then Return
        Dim paths = TryCast(e.Data.GetData(DataFormats.FileDrop), String())
        If paths Is Nothing OrElse paths.Length = 0 Then Return
        Dim files As New List(Of String)()
        For Each p In paths
            If File.Exists(p) Then
                files.Add(p)
            ElseIf Directory.Exists(p) Then
                Notify("المجلدات غير مدعومة — اسحب ملفاً أو عدة ملفات فقط.", ToolTipIcon.Warning)
            End If
        Next
        If files.Count = 0 Then Return
        If pnlServer.Visible AndAlso serverEng.IsRunning Then
            serverEng.SendFiles(files.ToArray())
        ElseIf pnlClient.Visible AndAlso clientEng.IsRunning Then
            clientEng.SendFiles(files.ToArray())
        Else
            Notify("اختر الدور وشغّل الاتصال أولاً، ثم اسحب الملف على النافذة.", ToolTipIcon.Info)
        End If
    End Sub

    Private Shared Function PercentText(done As Long, total As Long) As String
        If total <= 0 Then Return "100%"
        Dim pct = CInt(Math.Max(0.0, Math.Min(100.0, done * 100.0 / CDbl(total))))
        Return pct.ToString() & "%"
    End Function

    Private Shared Function ShortFile(name As String) As String
        If name Is Nothing Then Return ""
        If name.Length <= 36 Then Return name
        Return name.Substring(0, 33) & "..."
    End Function

    Private Sub Notify(text As String, icon As ToolTipIcon)
        Try
            If tray IsNot Nothing AndAlso tray.Visible Then
                Dim t = If(text.Length > 240, text.Substring(0, 237) & "...", text)
                tray.ShowBalloonTip(3500, "ShareMouse", t, icon)
            End If
        Catch ex As Exception
            Debug.WriteLine(ex.Message)
        End Try
    End Sub

    ' ---------- السيرفر (SENDER ENGINE) ----------
    Private Sub serverEng_FileSendProgress(fileName As String, sent As Long, total As Long) Handles serverEng.FileSendProgress
        UiPost(Sub()
                   ShowFileProgress(pbServerFile, lblServerFile, "📤 إرسال: " & ShortFile(fileName), sent, total, True)
               End Sub)
    End Sub

    Private Sub serverEng_FileSendCompleted(fileName As String) Handles serverEng.FileSendCompleted
        UiPost(Sub()
                   HideFileProgress(pbServerFile, lblServerFile)
                   fileLastTick = Environment.TickCount
                   fileLastSent = 0
                   fileLastRecv = 0
                   ApplyStatus(lblServerStatus, serverStatusText, serverStatusLevel)
                   Notify("✅ أُرسل إلى الجهاز الآخر: " & ShortFile(fileName), ToolTipIcon.Info)
               End Sub)
    End Sub

    Private Sub serverEng_FileSendFailed(fileName As String, reason As String) Handles serverEng.FileSendFailed
        UiPost(Sub()
                   HideFileProgress(pbServerFile, lblServerFile)
                   fileLastTick = Environment.TickCount
                   fileLastSent = 0
                   fileLastRecv = 0
                   ApplyStatus(lblServerStatus, serverStatusText, serverStatusLevel)
                   Notify("❌ فشل إرسال " & ShortFile(fileName) & ": " & reason, ToolTipIcon.Warning)
               End Sub)
    End Sub

    Private Sub serverEng_FileReceiveProgress(fileName As String, done As Long, total As Long) Handles serverEng.FileReceiveProgress
        UiPost(Sub()
                   ShowFileProgress(pbServerFile, lblServerFile, "📥 استلام: " & ShortFile(fileName), done, total, False)
               End Sub)
    End Sub

    Private Sub serverEng_FileReceiveCompleted(fileName As String, savedPath As String) Handles serverEng.FileReceiveCompleted
        UiPost(Sub()
                   HideFileProgress(pbServerFile, lblServerFile)
                   fileLastTick = Environment.TickCount
                   fileLastSent = 0
                   fileLastRecv = 0
                   ApplyStatus(lblServerStatus, serverStatusText, serverStatusLevel)
                   Notify("✅ استُلم في مجلد البرنامج: " & ShortFile(fileName), ToolTipIcon.Info)
               End Sub)
    End Sub

    Private Sub serverEng_FileReceiveFailed(fileName As String, reason As String) Handles serverEng.FileReceiveFailed
        UiPost(Sub()
                   HideFileProgress(pbServerFile, lblServerFile)
                   fileLastTick = Environment.TickCount
                   fileLastSent = 0
                   fileLastRecv = 0
                   ApplyStatus(lblServerStatus, serverStatusText, serverStatusLevel)
                   Notify("❌ فشل استلام " & ShortFile(fileName) & ": " & reason, ToolTipIcon.Warning)
               End Sub)
    End Sub

    ' ---------- العميل (RECEIVER ENGINE) ----------
    Private Sub clientEng_FileSendProgress(fileName As String, sent As Long, total As Long) Handles clientEng.FileSendProgress
        UiPost(Sub()
                   ShowFileProgress(pbClientFile, lblClientFile, "📤 إرسال: " & ShortFile(fileName), sent, total, True)
               End Sub)
    End Sub

    Private Sub clientEng_FileSendCompleted(fileName As String) Handles clientEng.FileSendCompleted
        UiPost(Sub()
                   HideFileProgress(pbClientFile, lblClientFile)
                   fileLastTick = Environment.TickCount
                   fileLastSent = 0
                   fileLastRecv = 0
                   ApplyStatus(lblClientStatus, clientStatusText, clientStatusLevel)
                   Notify("✅ أُرسل إلى الجهاز الآخر: " & ShortFile(fileName), ToolTipIcon.Info)
               End Sub)
    End Sub

    Private Sub clientEng_FileSendFailed(fileName As String, reason As String) Handles clientEng.FileSendFailed
        UiPost(Sub()
                   HideFileProgress(pbClientFile, lblClientFile)
                   fileLastTick = Environment.TickCount
                   fileLastSent = 0
                   fileLastRecv = 0
                   ApplyStatus(lblClientStatus, clientStatusText, clientStatusLevel)
                   Notify("❌ فشل إرسال " & ShortFile(fileName) & ": " & reason, ToolTipIcon.Warning)
               End Sub)
    End Sub

    Private Sub clientEng_FileReceiveProgress(fileName As String, done As Long, total As Long) Handles clientEng.FileReceiveProgress
        UiPost(Sub()
                   ShowFileProgress(pbClientFile, lblClientFile, "📥 استلام: " & ShortFile(fileName), done, total, False)
               End Sub)
    End Sub

    Private Sub clientEng_FileReceiveCompleted(fileName As String, savedPath As String) Handles clientEng.FileReceiveCompleted
        UiPost(Sub()
                   HideFileProgress(pbClientFile, lblClientFile)
                   fileLastTick = Environment.TickCount
                   fileLastSent = 0
                   fileLastRecv = 0
                   ApplyStatus(lblClientStatus, clientStatusText, clientStatusLevel)
                   Notify("✅ استُلم في مجلد البرنامج: " & ShortFile(fileName), ToolTipIcon.Info)
               End Sub)
    End Sub

    Private Sub clientEng_FileReceiveFailed(fileName As String, reason As String) Handles clientEng.FileReceiveFailed
        UiPost(Sub()
                   HideFileProgress(pbClientFile, lblClientFile)
                   fileLastTick = Environment.TickCount
                   fileLastSent = 0
                   fileLastRecv = 0
                   ApplyStatus(lblClientStatus, clientStatusText, clientStatusLevel)
                   Notify("❌ فشل استلام " & ShortFile(fileName) & ": " & reason, ToolTipIcon.Warning)
               End Sub)
    End Sub

    ' ====================================================================
    '  شريط التقدم وسرعة النقل
    ' ====================================================================
    Private Sub ShowFileProgress(pb As ProgressBar, lbl As Label, text As String, done As Long, total As Long, isSend As Boolean)
        pb.Visible = True
        pb.Maximum = CInt(Math.Min(total, Integer.MaxValue))
        pb.Value = CInt(Math.Min(done, Integer.MaxValue))
        Dim pct = If(total <= 0, 0, CInt(done * 100.0 / CDbl(total)))
        Dim speedBps = CalcSpeed(isSend, done)
        lbl.Text = text & "   " & pct.ToString() & "%   " & FormatSpeed(speedBps)
    End Sub

    Private Sub HideFileProgress(pb As ProgressBar, lbl As Label)
        pb.Visible = False
        pb.Value = 0
        lbl.Text = ""
    End Sub

    Private Function CalcSpeed(isSend As Boolean, done As Long) As Double
        Dim now = Environment.TickCount
        Dim elapsedMs = now - fileLastTick
        If elapsedMs < 100 Then Return -1 ' لم يحن وقت قياس السرعة بعد
        Dim deltaBytes As Long
        If isSend Then
            deltaBytes = done - fileLastSent
            fileLastSent = done
        Else
            deltaBytes = done - fileLastRecv
            fileLastRecv = done
        End If
        fileLastTick = now
        Return deltaBytes * 1000.0 / Math.Max(1, elapsedMs) ' بايت/ثانية
    End Function

    Private Function FormatSpeed(bytesPerSecond As Double) As String
        If bytesPerSecond < 0 Then Return "قياس السرعة..."
        If bytesPerSecond >= 1048576 Then Return (bytesPerSecond / 1048576).ToString("0.00") & " ميغا/ث"
        If bytesPerSecond >= 1024 Then Return (bytesPerSecond / 1024).ToString("0.00") & " كيلو/ث"
        Return bytesPerSecond.ToString("0") & " بايت/ث"
    End Function

    Private Function GetLocalIPs() As String
        Dim list As New List(Of String)()
        Try
            For Each ni In NetworkInterface.GetAllNetworkInterfaces()
                If ni.OperationalStatus <> OperationalStatus.Up Then Continue For
                If ni.NetworkInterfaceType = NetworkInterfaceType.Loopback OrElse ni.NetworkInterfaceType = NetworkInterfaceType.Tunnel Then Continue For
                For Each ua In ni.GetIPProperties().UnicastAddresses
                    If ua.Address.AddressFamily = AddressFamily.InterNetwork Then list.Add(ua.Address.ToString())
                Next
            Next
        Catch
        End Try
        If list.Count = 0 Then Return "غير متوفر"
        Return String.Join("  |  ", list.ToArray())
    End Function

    ''' <summary>يضيف قاعدة الجدار الناري للمنفذ مرة واحدة فقط (تظهر نافذة UAC عند الحاجة).</summary>
    Private Sub EnsureFirewall()
        ThreadPool.QueueUserWorkItem(
            Sub(state)
                Try
                    Dim chk As New ProcessStartInfo("netsh", "advfirewall firewall show rule name=ShareMouseApp")
                    chk.UseShellExecute = False
                    chk.CreateNoWindow = True
                    chk.RedirectStandardOutput = True
                    Using p = Process.Start(chk)
                        p.StandardOutput.ReadToEnd()
                        p.WaitForExit()
                        If p.ExitCode = 0 Then Return
                    End Using
                    Dim add As New ProcessStartInfo("netsh",
                        "advfirewall firewall add rule name=ShareMouseApp dir=in action=allow protocol=TCP localport=" & Wire.Port & " profile=any")
                    add.UseShellExecute = True
                    add.Verb = "runas"
                    add.WindowStyle = ProcessWindowStyle.Hidden
                    Using p2 = Process.Start(add)
                        p2.WaitForExit()
                    End Using
                Catch
                End Try
            End Sub)
    End Sub
End Class
