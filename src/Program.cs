using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace AuditorDisco
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            string inicio = ParseRutaArg(args);
            AppState.Initialize();

            if (Console.IsInputRedirected)
            {
                Console.WriteLine("Ejecuta esta herramienta en una ventana de consola.");
                return 1;
            }

            Encoding cv = Console.OutputEncoding;
            try
            {
                Console.OutputEncoding = Encoding.UTF8;
                Console.CursorVisible = false;
                try { Console.Title = "Auditor de Disco"; } catch { }

                if (!string.IsNullOrEmpty(inicio)) AppState.Objetivo = Actions.ResolveObjetivo(inicio);
                if (string.IsNullOrEmpty(AppState.Objetivo)) AppState.Objetivo = Actions.SelectObjetivo();

                int pos = 0;
                while (true)
                {
                    var nombres = new List<string>
                    {
                        "LIMPIEZA AUTOMÁTICA (basura segura, en un paso)",
                        "Archivos basura (temporales, cachés, Papelera)",
                        "Archivos más pesados",
                        "Carpetas por tamaño (explorar)",
                        "Espacio por tipo de archivo",
                        "Reporte de la carpeta Descargas",
                        "Archivos duplicados",
                        "Archivos antiguos",
                        "Carpetas vacías",
                        "Consejos y salud del disco",
                        "Exportar reporte completo a HTML",
                        "Historial de eliminaciones",
                        "Cambiar disco o carpeta",
                        "Volver a analizar"
                    };
                    var acciones = new List<Action>
                    {
                        Screens.ShowAutomatica,
                        Screens.ShowBasura,
                        Screens.ShowPesados,
                        Screens.ShowExplorador,
                        Screens.ShowTipos,
                        Screens.ShowDescargas,
                        Screens.ShowDuplicados,
                        Screens.ShowAntiguos,
                        Screens.ShowVacias,
                        Screens.ShowConsejos,
                        delegate { Screens.ShowGuardado(Screens.ExportReporte()); },
                        Screens.ShowHistorial,
                        delegate { string nuevo = Actions.SelectObjetivo(); if (!string.IsNullOrEmpty(nuevo)) { AppState.Objetivo = nuevo; AppState.Analisis = null; } },
                        delegate { AppState.Analisis = null; Actions.ConfirmAnalisis(); }
                    };

                    if (!AppState.Admin)
                    {
                        nombres.Add("Reiniciar como administrador");
                        acciones.Add(delegate { if (Screens.RestartAdmin()) AppState.Salir = true; });
                    }
                    nombres.Add("Salir");
                    acciones.Add(delegate { AppState.Salir = true; });

                    string obj = !string.IsNullOrEmpty(AppState.Objetivo) ? AppState.Objetivo : "(sin elegir)";
                    string info = "";
                    if (!string.IsNullOrEmpty(AppState.Objetivo) && Regex.IsMatch(AppState.Objetivo, "^[A-Za-z]:"))
                    {
                        DriveInfo d = new DriveInfo(AppState.Objetivo.Substring(0, 2));
                        if (d.IsReady && d.TotalSize > 0)
                        {
                            double fr = 1.0 - (double)d.TotalFreeSpace / d.TotalSize;
                            info = string.Format("{0} {1:P0} usado, {2} libres", Tui.GetBarra(fr, 20), fr, Tui.FormatTam(d.TotalFreeSpace));
                        }
                    }

                    string adm = AppState.Admin ? "administrador" : "sin administrador";
                    string est = AppState.Analisis != null ? "analizado " + AppState.FechaAnalisis.ToString("HH:mm") : "sin analizar";
                    string lib = AppState.Liberado > 0 ? " · liberado " + Tui.FormatTam(AppState.Liberado) : "";

                    int sel = Tui.ShowMenu(string.Format("AUDITOR DE DISCO · {0}  {1}", obj, info), adm + " · " + est + lib, nombres, pos);
                    if (sel < 0)
                    {
                        Tui.ShowTitulo("Salir");
                        if (Tui.ReadSiNo("¿Salir de la herramienta?")) break;
                        continue;
                    }

                    pos = sel;
                    AppState.Salir = false;
                    try
                    {
                        acciones[sel]();
                    }
                    catch (Exception ex)
                    {
                        Tui.ShowTitulo("Error inesperado");
                        Tui.WriteColored("  " + ex.Message, ConsoleColor.Red);
                        Tui.WriteColored("  " + ex.StackTrace, ConsoleColor.DarkGray);
                        Tui.WaitTecla();
                    }
                    if (AppState.Salir) break;
                }
            }
            finally
            {
                Console.CursorVisible = true;
                try { Console.OutputEncoding = cv; } catch { }
                Console.Clear();
                if (AppState.Liberado > 0) Tui.WriteColored("Espacio liberado en esta sesión: " + Tui.FormatTam(AppState.Liberado), ConsoleColor.Green);
            }
            return 0;
        }

        private static string ParseRutaArg(string[] args)
        {
            if (args == null || args.Length == 0) return null;
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "-Ruta", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    return args[i + 1];
            }
            if (!args[0].StartsWith("-")) return args[0];
            return null;
        }
    }
}
