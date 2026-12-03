using System;
using System.Windows.Forms;

namespace RamonSlagCurve
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e)
            {
                MessageBox.Show(e.Exception.ToString(), "未处理的异常",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            };
            Application.Run(new FrmMain());
        }
    }
}
