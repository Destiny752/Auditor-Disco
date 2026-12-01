using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;

namespace AuditorDiscoLauncher
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            try { Console.Title = "Auditor de Disco"; } catch { }

            string exePath = Assembly.GetExecutingAssembly().Location;
            string exeDir = Path.GetDirectoryName(exePath) ?? Environment.CurrentDirectory;
            string tempDir = Path.Combine(Path.GetTempPath(), "AuditorDisco_" + Guid.NewGuid().ToString("N"));
            string tempScript = Path.Combine(tempDir, "AuditorDisco.ps1");

            // Dejar que PowerShell gestione Ctrl+C sin matar el lanzador antes de limpiar.
            Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs e)
            {
                e.Cancel = true;
            };

            try
            {
                Directory.CreateDirectory(tempDir);
                ExtractScript(tempScript);

                string psExe = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.System),
                    @"WindowsPowerShell\v1.0\powershell.exe");
                if (!File.Exists(psExe))
                    psExe = "powershell.exe";

                var sb = new StringBuilder();
                sb.Append("-NoProfile -STA -ExecutionPolicy Bypass -File ");
                sb.Append(QuoteArg(tempScript));
                for (int i = 0; i < args.Length; i++)
                {
                    sb.Append(' ');
                    sb.Append(QuoteArg(args[i]));
                }

                var psi = new ProcessStartInfo
                {
                    FileName = psExe,
                    Arguments = sb.ToString(),
                    UseShellExecute = false,
                    WorkingDirectory = exeDir
                };
                psi.EnvironmentVariables["AUDITOR_DISCO_DIR"] = exeDir;
                psi.EnvironmentVariables["AUDITOR_DISCO_EXE"] = exePath;

                using (Process proc = Process.Start(psi))
                {
                    if (proc == null)
                    {
                        Console.Error.WriteLine("No se pudo iniciar PowerShell.");
                        return 1;
                    }
                    proc.WaitForExit();
                    return proc.ExitCode;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Error al ejecutar Auditor de Disco: " + ex.Message);
                return 1;
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempDir))
                        Directory.Delete(tempDir, true);
                }
                catch { }
            }
        }

        private static void ExtractScript(string destination)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream src = asm.GetManifestResourceStream("AuditorDisco.ps1"))
            {
                if (src == null)
                    throw new InvalidOperationException("No se encontró el recurso embebido AuditorDisco.ps1.");
                using (FileStream dst = File.Create(destination))
                {
                    src.CopyTo(dst);
                }
            }
        }

        private static string QuoteArg(string arg)
        {
            if (string.IsNullOrEmpty(arg)) return "\"\"";
            if (arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
            var sb = new StringBuilder("\"");
            int backslashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\')
                {
                    backslashes++;
                }
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    sb.Append('\\', backslashes);
                    sb.Append(c);
                    backslashes = 0;
                }
            }
            sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }
    }
}
