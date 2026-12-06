using System;
using System.Windows.Forms;

namespace GIS.AddOn
{
    internal static class MainThreadDispatcher
    {
        private static Control _control;

        public static void Initialize()
        {
            if (_control == null)
            {
                _control = new Control();
                IntPtr _ = _control.Handle; // Force handle creation on the main SAP STA thread
            }
        }

        public static T Invoke<T>(Func<T> func)
        {
            if (_control != null && !_control.IsDisposed && _control.InvokeRequired)
            {
                return (T)_control.Invoke(func);
            }
            return func();
        }
    }
}
