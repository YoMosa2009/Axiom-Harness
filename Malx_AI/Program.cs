using System;
using System.IO;
using System.Runtime.CompilerServices;
using Malx_AI.Agent;

namespace Malx_AI
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            // The app starts itself to run a command locked in. That copy must not touch the app's data or open a window.
            if (args is [WindowsBox.Argument, ..])
                return WindowsBox.RunHelper(args);
            if (args is [GraphicsCards.Argument])
                return GraphicsCards.RunHelper();
            GraphicsCards.Helper = Environment.ProcessPath;
            WindowsBox.Helper = Environment.ProcessPath;
            WindowsBox.Data = AppDataPaths.Root;
            return RunApp();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int RunApp()
        {
            var app = new App();
            app.InitializeComponent();
            return app.Run();
        }
    }
}
