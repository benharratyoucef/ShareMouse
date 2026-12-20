Imports System.Threading

Friend Module Program

    <STAThread()>
    Friend Sub Main(args As String())
        If Array.IndexOf(args, "--selftest-transfer") >= 0 Then
            Dim ok = DragSelfTest.Run(Array.IndexOf(args, "--full") >= 0)
            Console.WriteLine(If(ok, "EXIT:0", "EXIT:1"))
            Return
        End If

        ' إحداثيات حقيقية (بكسل فعلي) على كل الأجهزة مهما كان تكبير الشاشة
        Try
            Native.SetProcessDPIAware()
        Catch
        End Try

        Dim createdNew As Boolean = False
        Using mtx As New Mutex(True, "ShareMouseApp.SingleInstance.v2", createdNew)
            If Not createdNew Then
                MessageBox.Show("البرنامج يعمل بالفعل (ابحث عن أيقونته بجانب الساعة).", "ShareMouse",
                                MessageBoxButtons.OK, MessageBoxIcon.Information)
                Return
            End If
            Application.EnableVisualStyles()
            Application.SetCompatibleTextRenderingDefault(False)
            Try
                Native.timeBeginPeriod(1UI)
            Catch
            End Try
            Application.Run(New Form1)
            Try
                Native.timeEndPeriod(1UI)
            Catch
            End Try
        End Using
    End Sub

End Module
