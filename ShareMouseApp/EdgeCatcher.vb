Option Strict On
Option Explicit On

Imports System.Diagnostics
Imports System.IO
Imports System.Runtime.InteropServices
Imports System.Threading

Friend Module DragLog
    Private ReadOnly sync As New Object()
    Private ReadOnly path As String = System.IO.Path.Combine(DragBridge.StagingRoot, "drag.log")

    Friend Sub Write(line As String)
        Try
            SyncLock sync
                Directory.CreateDirectory(DragBridge.StagingRoot)
                File.AppendAllText(path, DateTime.Now.ToString("HH:mm:ss.fff") & "  " & line & Environment.NewLine)
            End SyncLock
        Catch ex As Exception
            Debug.WriteLine(ex.Message)
        End Try
    End Sub
End Module

''' <summary>شريط شفاف بعرض 6px عند الحافة المشتركة يلتقط FileDrop أثناء السحب فقط.</summary>
Friend NotInheritable Class EdgeCatcher
    Inherits Form

    Public Event FilesCaptured(paths As String(), side As ScreenSide, ratio As Double)

    Private ReadOnly side As ScreenSide
    Private ReadOnly timer As System.Windows.Forms.Timer
    Private captured As Boolean
    Private visibleNow As Boolean

    Friend Sub New(s As ScreenSide)
        side = s
        FormBorderStyle = FormBorderStyle.None
        ShowInTaskbar = False
        StartPosition = FormStartPosition.Manual
        TopMost = True
        AllowDrop = True
        BackColor = Color.Cyan
        Opacity = 1.0F

        timer = New System.Windows.Forms.Timer()
        timer.Interval = 30
        AddHandler timer.Tick, AddressOf Tick
    End Sub

    Protected Overrides ReadOnly Property ShowWithoutActivation As Boolean
        Get
            Return True
        End Get
    End Property

    Protected Overrides ReadOnly Property CreateParams As CreateParams
        Get
            Dim cp = MyBase.CreateParams
            cp.ExStyle = cp.ExStyle Or &H8000000 Or &H80 Or &H80000   ' NOACTIVATE | TOOLWINDOW | LAYERED
            Return cp
        End Get
    End Property

    Protected Overrides Sub OnHandleCreated(e As EventArgs)
        MyBase.OnHandleCreated(e)
        Try
            Native.SetLayeredWindowAttributes(Handle, 0, 1, &H2UI)  ' alpha = 1 وليس 0 كي يستقبل الإسقاط
        Catch ex As Exception
            DragLog.Write("SetLayeredWindowAttributes: " & ex.Message)
        End Try
    End Sub

    Friend Sub StartWatcher()
        If Not timer.Enabled Then
            timer.Start()
            DragLog.Write("EdgeCatcher started: " & side.ToString())
        End If
    End Sub

    Friend Sub StopWatcher()
        timer.Stop()
        If visibleNow Then Hide()
        visibleNow = False
        captured = False
    End Sub

    Private Sub Tick(sender As Object, e As EventArgs)
        Try
            Dim held = (Native.GetAsyncKeyState(Native.VK_LBUTTON) And &H8000S) <> 0
            If Not held Then
                captured = False
                If visibleNow Then Hide()
                visibleNow = False
                Return
            End If

            Dim vs = SystemInformation.VirtualScreen
            Dim p As NativePoint
            Native.GetCursorPos(p)
            Dim near As Boolean
            Select Case side
                Case ScreenSide.Right : near = p.X >= vs.Right - 40
                Case ScreenSide.Left : near = p.X <= vs.Left + 40
                Case ScreenSide.Top : near = p.Y <= vs.Top + 40
                Case Else : near = p.Y >= vs.Bottom - 40
            End Select

            If near Then
                If Not visibleNow Then
                    Bounds = StripBounds(vs)
                    Show()
                    visibleNow = True
                    DragLog.Write("EdgeCatcher shown: " & side.ToString() & " cursor=" & p.X & "," & p.Y)
                End If
            ElseIf visibleNow Then
                Hide()
                visibleNow = False
                captured = False
            End If
        Catch ex As Exception
            DragLog.Write("Tick: " & ex.Message)
        End Try
    End Sub

    Private Function StripBounds(vs As Rectangle) As Rectangle
        Const w As Integer = 6
        Select Case side
            Case ScreenSide.Right : Return New Rectangle(vs.Right - w, vs.Top, w, vs.Height)
            Case ScreenSide.Left : Return New Rectangle(vs.Left, vs.Top, w, vs.Height)
            Case ScreenSide.Top : Return New Rectangle(vs.Left, vs.Top, vs.Width, w)
            Case Else : Return New Rectangle(vs.Left, vs.Bottom - w, vs.Width, w)
        End Select
    End Function

    Protected Overrides Sub OnDragEnter(e As DragEventArgs)
        MyBase.OnDragEnter(e)
        Try
            If captured Then
                e.Effect = DragDropEffects.None
                Return
            End If
            If e.Data Is Nothing OrElse Not e.Data.GetDataPresent(DataFormats.FileDrop) Then
                e.Effect = DragDropEffects.None
                Return
            End If
            Dim paths = TryCast(e.Data.GetData(DataFormats.FileDrop), String())
            If paths Is Nothing OrElse paths.Length = 0 Then
                e.Effect = DragDropEffects.None
                Return
            End If
            Dim real As New List(Of String)()
            For Each p In paths
                If System.IO.File.Exists(p) OrElse Directory.Exists(p) Then real.Add(p)
            Next
            If real.Count = 0 Then
                e.Effect = DragDropEffects.None
                Return
            End If
            e.Effect = DragDropEffects.Copy
            captured = True
            DragLog.Write("DragEnter captured " & real.Count & " entries on " & side.ToString() & ": " & real(0))
            Dim ratio = RatioAtCursor()
            RaiseEvent FilesCaptured(real.ToArray(), side, ratio)
        Catch ex As Exception
            DragLog.Write("DragEnter: " & ex.Message)
            e.Effect = DragDropEffects.None
        End Try
    End Sub

    Private Function RatioAtCursor() As Double
        Dim vs = SystemInformation.VirtualScreen
        Dim p As NativePoint
        Native.GetCursorPos(p)
        If side = ScreenSide.Right OrElse side = ScreenSide.Left Then
            Return Math.Max(0.0, Math.Min(1.0, (p.Y - vs.Top) / CDbl(Math.Max(1, vs.Height - 1))))
        End If
        Return Math.Max(0.0, Math.Min(1.0, (p.X - vs.Left) / CDbl(Math.Max(1, vs.Width - 1))))
    End Function

    Protected Overrides Sub OnDragOver(e As DragEventArgs)
        MyBase.OnDragOver(e)
        e.Effect = If(captured, DragDropEffects.None, DragDropEffects.Copy)
    End Sub

    Protected Overrides Sub OnDragDrop(e As DragEventArgs)
        MyBase.OnDragDrop(e)
        e.Effect = DragDropEffects.None   ' لا نسخ محلي على الجهاز المصدر
    End Sub

    Protected Overrides Sub Dispose(disposing As Boolean)
        If disposing AndAlso timer IsNot Nothing Then timer.Dispose()
        MyBase.Dispose(disposing)
    End Sub
End Class
