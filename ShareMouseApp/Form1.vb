Imports System.Net
Imports System.Net.Sockets
Imports System.Text
Imports System.Threading
Imports System.Runtime.InteropServices

Public Class Form1
    ' استيراد دوال ويندوز للتحكم المتقدم بالماوس
    <DllImport("user32.dll")>
    Private Shared Sub mouse_event(dwFlags As UInt32, dx As UInt32, dy As UInt32, dwData As UInt32, dwExtraInfo As IntPtr)
    End Sub

    Private Const MOUSEEVENTF_MOVE As UInt32 = &H1
    Private Const MOUSEEVENTF_LEFTDOWN As UInt32 = &H2
    Private Const MOUSEEVENTF_LEFTUP As UInt32 = &H4
    Private Const MOUSEEVENTF_RIGHTDOWN As UInt32 = &H8
    Private Const MOUSEEVENTF_RIGHTUP As UInt32 = &H10

    Private udpClient As UdpClient
    Private receiveThread As Thread
    Private isRunning As Boolean = False
    Private isSender As Boolean = False
    Private port As Integer = 11000

    ' عناصر الواجهة (سيتم تعريفها في Designer لاحقاً أو برمجياً هنا للتبسيط)
    Private WithEvents btnStartSender As Button
    Private WithEvents btnStartReceiver As Button
    Private WithEvents txtTargetIP As TextBox
    Private WithEvents lblStatus As Label

    Public Sub New()
        InitializeComponent()
        SetupManualUI()
    End Sub

    Private Sub SetupManualUI()
        Me.Text = "Share Mouse & Keyboard"
        Me.Size = New Size(400, 250)

        lblStatus = New Label With {.Text = "Status: Ready", .Location = New Point(20, 20), .Size = New Size(300, 20)}
        txtTargetIP = New TextBox With {.Text = "127.0.0.1", .Location = New Point(20, 50), .Width = 150}
        btnStartSender = New Button With {.Text = "Start Sender (Host)", .Location = New Point(20, 80), .Size = New Size(150, 30)}
        btnStartReceiver = New Button With {.Text = "Start Receiver (Target)", .Location = New Point(180, 80), .Size = New Size(150, 30)}

        Me.Controls.Add(lblStatus)
        Me.Controls.Add(txtTargetIP)
        Me.Controls.Add(btnStartSender)
        Me.Controls.Add(btnStartReceiver)
    End Sub

    ' منطق المستقبل (Receiver)
    Private Sub StartReceiver()
        Try
            udpClient = New UdpClient(port)
            isRunning = True
            receiveThread = New Thread(AddressOf ReceiverLoop)
            receiveThread.IsBackground = True
            receiveThread.Start()
            lblStatus.Text = "Status: Receiving inputs..."
        Catch ex As Exception
            MessageBox.Show("Error starting receiver: " & ex.Message)
        End Try
    End Sub

    Private Sub ReceiverLoop()
        Dim remoteEP As New IPEndPoint(IPAddress.Any, port)
        While isRunning
            Try
                Dim data = udpClient.Receive(remoteEP)
                Dim message = Encoding.ASCII.GetString(data)
                Dim parts = message.Split(":"c)

                If parts(0) = "M" Then ' Mouse Move
                    Dim x = Integer.Parse(parts(1))
                    Dim y = Integer.Parse(parts(2))
                    ' تحويل الإحداثيات المطلقة لشاشة المستقبل
                    Me.Invoke(Sub() Cursor.Position = New Point(x, y))
                ElseIf parts(0) = "K" Then ' Key
                    SendKeys.SendWait(parts(1))
                ElseIf parts(0) = "C" Then ' Click
                    Dim btn = parts(1)
                    If btn = "L" Then
                        mouse_event(MOUSEEVENTF_LEFTDOWN Or MOUSEEVENTF_LEFTUP, 0, 0, 0, IntPtr.Zero)
                    ElseIf btn = "R" Then
                        mouse_event(MOUSEEVENTF_RIGHTDOWN Or MOUSEEVENTF_RIGHTUP, 0, 0, 0, IntPtr.Zero)
                    End If
                End If
            Catch ex As Exception
                ' استمرار العمل عند حدوث خطأ بسيط
            End Try
        End While
    End Sub

    ' منطق المرسل (Sender)
    Private Sub StartSender()
        isSender = True
        isRunning = True
        Dim targetIP = txtTargetIP.Text
        Dim sendThread As New Thread(Sub() SenderLoop(targetIP))
        sendThread.IsBackground = True
        sendThread.Start()
        lblStatus.Text = "Status: Sending inputs to " & targetIP
        
        ' التقاط المفاتيح
        Me.KeyPreview = True
    End Sub

    Private Sub SenderLoop(ip As String)
        Dim client As New UdpClient()
        Dim targetEP As New IPEndPoint(IPAddress.Parse(ip), port)
        Dim lastPos As Point = Cursor.Position

        While isRunning
            Try
                Dim currentPos = Cursor.Position
                If currentPos <> lastPos Then
                    Dim msg = $"M:{currentPos.X}:{currentPos.Y}"
                    Dim data = Encoding.ASCII.GetBytes(msg)
                    client.Send(data, data.Length, targetEP)
                    lastPos = currentPos
                End If
                Thread.Sleep(10) ' موازنة الأداء
            Catch ex As Exception
            End Try
        End While
    End Sub

    Private Sub Form1_KeyDown(sender As Object, e As KeyEventArgs) Handles Me.KeyDown
        If isSender AndAlso isRunning Then
            SendNetworkKey(e.KeyCode.ToString())
        End If
    End Sub

    Private Sub SendNetworkKey(key As String)
        Try
            Dim client As New UdpClient()
            Dim targetEP As New IPEndPoint(IPAddress.Parse(txtTargetIP.Text), port)
            Dim msg = $"K:{key}"
            Dim data = Encoding.ASCII.GetBytes(msg)
            client.Send(data, data.Length, targetEP)
        Catch ex As Exception
        End Try
    End Sub

    Private Sub btnStartSender_Click(sender As Object, e As EventArgs) Handles btnStartSender.Click
        StartSender()
        btnStartSender.Enabled = False
        btnStartReceiver.Enabled = False
    End Sub

    Private Sub btnStartReceiver_Click(sender As Object, e As EventArgs) Handles btnStartReceiver.Click
        StartReceiver()
        btnStartSender.Enabled = False
        btnStartReceiver.Enabled = False
    End Sub

    Private Sub Form1_FormClosing(sender As Object, e As FormClosingEventArgs) Handles Me.FormClosing
        isRunning = False
        If udpClient IsNot Nothing Then udpClient.Close()
    End Sub
End Class
