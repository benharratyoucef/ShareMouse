Option Strict On
Option Explicit On

Imports System.Runtime.InteropServices
Imports System.Threading

''' <summary>يبدأ جلسة Drag&Drop حقيقية داخل Windows من ملفات وصلت من الجهاز الآخر.</summary>
Friend Module VirtualDrag
    ''' <summary>يبدأ السحب على خيط STA مستقل؛ الفأرة تُحقن بضغطة ليسرى ثم DoDragDrop يتحرك مع الحركة القادمة من الطرف الآخر.</summary>
    Public Sub Begin(paths As String(), finished As Action(Of DragDropEffects))
        If paths Is Nothing OrElse paths.Length = 0 Then Return
        Dim t As New Thread(Sub()
                                Dim result As DragDropEffects = DragDropEffects.None
                                Dim host As DragDropHost = Nothing
                                Try
                                    host = New DragDropHost(paths, Sub(r) result = r)
                                    Application.Run(host)
                                Catch ex As Exception
                                    System.Diagnostics.Debug.WriteLine("VirtualDrag: " & ex.Message)
                                Finally
                                    If host IsNot Nothing AndAlso Not host.IsDisposed Then
                                        Try
                                            host.BeginInvoke(DirectCast(Sub() host.Close(), Action))
                                        Catch ex As Exception
                                            System.Diagnostics.Debug.WriteLine(ex.Message)
                                        End Try
                                    End If
                                    If finished IsNot Nothing Then finished(result)
                                End Try
                            End Sub)
        t.IsBackground = True
        t.Name = "SM-VirtualDrag"
        t.SetApartmentState(ApartmentState.STA)
        t.Start()
    End Sub
End Module

Friend NotInheritable Class DragDropHost
    Inherits Form

    Private ReadOnly paths As String()
    Private ReadOnly finished As Action(Of DragDropEffects)
    Private started As Boolean

    Friend Sub New(filePaths As String(), onFinished As Action(Of DragDropEffects))
        paths = filePaths
        finished = onFinished
        FormBorderStyle = FormBorderStyle.FixedSingle
        ShowInTaskbar = False
        StartPosition = FormStartPosition.Manual
        TopMost = True
        Opacity = 1.0F
        BackColor = Color.FromArgb(30, 144, 255)   ' أزرق واضح للأنظار
        Size = New Size(300, 110)
        Dim wa = Screen.PrimaryScreen.WorkingArea
        Location = New Point(wa.Right - Width - 20, wa.Bottom - Height - 20)
        AllowDrop = False

        Dim lbl As New Label()
        lbl.Text = "📁 اسحب الملفات إلى المكان الذي تريده"
        lbl.Dock = DockStyle.Fill
        lbl.TextAlign = ContentAlignment.MiddleCenter
        lbl.Font = New Font("Segoe UI", 10F, FontStyle.Bold)
        lbl.ForeColor = Color.White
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
            cp.ExStyle = cp.ExStyle Or &H8000000 Or &H80   ' NOACTIVATE | TOOLWINDOW (بلا TRANSPARENT كي تستقبل الضغطة)
            Return cp
        End Get
    End Property

    Protected Overrides Sub OnShown(e As EventArgs)
        MyBase.OnShown(e)
        ' لا ننتظر وصول MouseDown إلى النافذة؛ نبدأ الجلسة مباشرة بعد حقن ضغطة ليسرى.
        BeginInvoke(DirectCast(Sub() StartDrag(), Action))
    End Sub

    Private Sub StartDrag()
        If started Then Return
        started = True
        Try
            Native.InjectMouse(MOUSEEVENTF_LEFTDOWN, 0UI)
        Catch ex As Exception
            DragLog.Write("Inject LEFTDOWN: " & ex.Message)
        End Try
        ' أخفِ المضيف فور بدء جلسة OLE كي لا يحجب هدف الإفلات الحقيقي.
        BeginInvoke(DirectCast(Sub() Hide(), Action))
        Dim data As New DataObject()
        data.SetData(DataFormats.FileDrop, paths)
        Dim effect As DragDropEffects = DragDropEffects.None
        DragLog.Write("VirtualDrag DoDragDrop start count=" & paths.Length.ToString())
        Try
            effect = DoDragDrop(data, DragDropEffects.Copy)
        Catch ex As Exception
            DragLog.Write("DoDragDrop: " & ex.Message)
        Finally
            DragLog.Write("VirtualDrag DoDragDrop result=" & effect.ToString())
            If finished IsNot Nothing Then finished(effect)
            BeginInvoke(DirectCast(Sub() Close(), Action))
        End Try
    End Sub
End Class
