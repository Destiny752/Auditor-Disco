using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace AuditorDisco
{
    public enum AccionLista { Esc, Enter, Subir, Eliminar }

    public struct ResultadoLista
    {
        public AccionLista Accion;
        public int Indice;
    }

    internal static class AppState
    {
        public static bool Admin;
        public static Analisis Analisis;
        public static DateTime FechaAnalisis;
        public static string Objetivo;
        public static string Perfil;
        public static string Local;
        public static string Roaming;
        public static string Win;
        public static string DirHerramienta;
        public static string DirReportes;
        public static string ExePath;
        public static long Liberado;
        public static string Descargas;
        public static List<string> Nubes = new List<string>();
        public static Dictionary<string, string> Tipos = new Dictionary<string, string>();
        public static Dictionary<string, long> CapPapelera = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        public static bool Salir;

        public static void Initialize()
        {
            WindowsIdentity id = WindowsIdentity.GetCurrent();
            WindowsPrincipal pr = new WindowsPrincipal(id);
            Admin = pr.IsInRole(WindowsBuiltInRole.Administrator);

            Perfil = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            Roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            Win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

            ExePath = Assembly.GetExecutingAssembly().Location;
            DirHerramienta = Path.GetDirectoryName(ExePath) ?? Environment.CurrentDirectory;
            DirReportes = Path.Combine(DirHerramienta, "Reportes");

            InitTipos();
            Descargas = GetCarpetaConocida("{374DE290-123F-4565-9164-39C4925E467B}", "Downloads");

            HashSet<string> nubesSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string env in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
            {
                string val = Environment.GetEnvironmentVariable(env);
                if (!string.IsNullOrEmpty(val) && nubesSet.Add(val)) Nubes.Add(val);
            }

            InitializeProteccion();
        }

        private static void InitTipos()
        {
            var mapa = new Dictionary<string, string>
            {
                { "Vídeo", ".mp4 .mkv .avi .mov .wmv .flv .webm .m4v .mpg .mpeg .ts .vob" },
                { "Imágenes", ".jpg .jpeg .png .gif .bmp .tif .tiff .webp .heic .raw .cr2 .nef .arw .psd .svg" },
                { "Música y audio", ".mp3 .wav .flac .aac .ogg .m4a .wma .opus" },
                { "Documentos", ".pdf .doc .docx .xls .xlsx .ppt .pptx .txt .odt .ods .odp .csv .epub .rtf .md" },
                { "Comprimidos", ".zip .rar .7z .tar .gz .bz2 .xz .tgz .zst" },
                { "Instaladores", ".msi .msix .msixbundle .appx .appxbundle .msu .msp" },
                { "Ejecutables", ".exe .dll .sys .ocx" },
                { "Discos e ISO", ".iso .img .vhd .vhdx .vmdk .vdi .qcow2 .wim .esd" },
                { "Copias", ".bak .old .backup .dmp .tmp" },
                { "Registros", ".log .etl .evtx" },
                { "Bases de datos", ".db .sqlite .mdf .ldf .pst .ost .accdb" },
                { "Juegos (datos)", ".pak .ucas .utoc .bundle .vpk .assets .rpf .wad" },
                { "Modelos IA", ".gguf .safetensors .ckpt .onnx .pt .pth" },
                { "Código", ".js .py .cs .java .cpp .c .h .html .css .json .xml .ps1 .php .go .rs" }
            };
            foreach (KeyValuePair<string, string> kv in mapa)
            {
                foreach (string ext in kv.Value.Split(' ')) Tipos[ext] = kv.Key;
            }
        }

        private static string GetCarpetaConocida(string nombre, string defecto)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders"))
                {
                    if (key != null)
                    {
                        object val = key.GetValue(nombre);
                        if (val != null)
                        {
                            string s = Environment.ExpandEnvironmentVariables(val.ToString());
                            if (!string.IsNullOrEmpty(s)) return s;
                        }
                    }
                }
            }
            catch { }
            return Path.Combine(Perfil, defecto);
        }

        private static void InitializeProteccion()
        {
            Proteccion.Bloqueados.Clear();
            Proteccion.Precaucion.Clear();
            Proteccion.Exactos.Clear();

            string[] bloq = new[]
            {
                Win,
                Environment.GetEnvironmentVariable("ProgramFiles"),
                Environment.GetEnvironmentVariable("ProgramFiles(x86)"),
                Environment.GetEnvironmentVariable("ProgramW6432"),
                Environment.GetEnvironmentVariable("ProgramData"),
                DirHerramienta
            };
            foreach (string r in bloq)
            {
                if (!string.IsNullOrEmpty(r)) Proteccion.Bloqueados.Add(r.TrimEnd('\\'));
            }

            Proteccion.Usuarios = Path.GetDirectoryName(Perfil) ?? "";
            Proteccion.Perfil = Perfil;

            foreach (string r in new[] { Path.Combine(Perfil, "AppData"), Local, Roaming })
            {
                Proteccion.Precaucion.Add(r);
                Proteccion.Exactos.Add(r);
            }

            Proteccion.Exactos.Add(Perfil);
            Proteccion.Exactos.Add(Descargas);
            foreach (string n in Nubes) Proteccion.Exactos.Add(n);

            Environment.SpecialFolder[] especiales = new[]
            {
                Environment.SpecialFolder.Desktop,
                Environment.SpecialFolder.MyDocuments,
                Environment.SpecialFolder.MyPictures,
                Environment.SpecialFolder.MyMusic,
                Environment.SpecialFolder.MyVideos,
                Environment.SpecialFolder.Favorites,
                Environment.SpecialFolder.StartMenu
            };
            foreach (Environment.SpecialFolder sf in especiales)
            {
                string r = Environment.GetFolderPath(sf);
                if (!string.IsNullOrEmpty(r)) Proteccion.Exactos.Add(r);
            }

            foreach (string n in new[] { "Desktop", "Documents", "Pictures", "Music", "Videos", "Downloads", "Contacts", "Links", "Searches", "Saved Games" })
            {
                Proteccion.Exactos.Add(Path.Combine(Perfil, n));
            }
        }
    }

    internal static class Tui
    {
        public static string FormatTam(double b)
        {
            const double KB = 1024.0;
            const double MB = KB * 1024.0;
            const double GB = MB * 1024.0;
            const double TB = GB * 1024.0;
            if (b >= TB) return string.Format("{0:N2} TB", b / TB);
            if (b >= GB) return string.Format("{0:N2} GB", b / GB);
            if (b >= MB) return string.Format("{0:N1} MB", b / MB);
            if (b >= KB) return string.Format("{0:N0} KB", b / KB);
            return string.Format("{0:N0} B", b);
        }

        public static string FormatCorto(string t, int n)
        {
            if (string.IsNullOrEmpty(t) || n < 4) return "";
            if (t.Length <= n) return t;
            int izq = (int)Math.Floor((n - 1) * 0.4);
            int der = n - 1 - izq;
            return t.Substring(0, izq) + "…" + t.Substring(t.Length - der);
        }

        public static string GetBarra(double frac, int n)
        {
            double clamped = Math.Max(0.0, Math.Min(1.0, frac));
            int k = (int)Math.Round(clamped * n);
            return new string('█', k) + new string('░', n - k);
        }

        public static long GetSuma(IEnumerable<Elem> lista)
        {
            long s = 0;
            if (lista == null) return 0;
            foreach (Elem x in lista) if (x != null) s += x.Bytes;
            return s;
        }

        public static ConsoleKeyInfo ReadTecla() { return Console.ReadKey(true); }
        public static bool TestTecla() { return Console.KeyAvailable; }

        public static void WriteColored(string text, ConsoleColor fg, ConsoleColor bg = ConsoleColor.Black, bool newLine = true)
        {
            ConsoleColor prevFg = Console.ForegroundColor;
            ConsoleColor prevBg = Console.BackgroundColor;
            Console.ForegroundColor = fg;
            Console.BackgroundColor = bg;
            if (newLine) Console.WriteLine(text);
            else Console.Write(text);
            Console.ForegroundColor = prevFg;
            Console.BackgroundColor = prevBg;
        }

        public static string ReadTexto(string mensaje)
        {
            Console.CursorVisible = true;
            WriteColored("  " + mensaje + " ", ConsoleColor.Yellow, ConsoleColor.Black, false);
            string r = Console.ReadLine() ?? "";
            Console.CursorVisible = false;
            return r;
        }

        public static void WaitTecla(string m = "Pulsa una tecla para continuar...")
        {
            Console.WriteLine();
            WriteColored("  " + m, ConsoleColor.DarkGray);
            ReadTecla();
        }

        public static bool ReadSiNo(string pregunta)
        {
            Console.WriteLine();
            WriteColored("  " + pregunta + " [S/N] ", ConsoleColor.Yellow, ConsoleColor.Black, false);
            while (true)
            {
                ConsoleKeyInfo k = ReadTecla();
                if (k.Key == ConsoleKey.S) { Console.WriteLine("Sí"); return true; }
                if (k.Key == ConsoleKey.N || k.Key == ConsoleKey.Escape) { Console.WriteLine("No"); return false; }
            }
        }

        public static bool ReadPalabra(string pregunta)
        {
            Console.WriteLine();
            string r = ReadTexto(pregunta + " Escribe ELIMINAR para continuar (o Enter para cancelar):").Trim();
            return string.Equals(r, "ELIMINAR", StringComparison.Ordinal);
        }

        public static void ShowTitulo(string t, string sub = "")
        {
            Console.Clear();
            Console.WriteLine();
            WriteColored("  " + t, ConsoleColor.Cyan);
            if (!string.IsNullOrEmpty(sub)) WriteColored("  " + sub, ConsoleColor.DarkGray);
            Console.WriteLine();
        }

        public static void WriteFila(int y, string t, ConsoleColor color = ConsoleColor.Gray, ConsoleColor fondo = ConsoleColor.Black)
        {
            int w = Math.Max(1, Console.WindowWidth - 1);
            if (t == null) t = "";
            if (t.Length > w) t = t.Substring(0, w);
            Console.SetCursorPosition(0, y);
            WriteColored(t.PadRight(w), color, fondo, false);
        }

        public static string GetDirReportes()
        {
            try
            {
                if (!Directory.Exists(AppState.DirReportes)) Directory.CreateDirectory(AppState.DirReportes);
            }
            catch
            {
                AppState.DirReportes = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "AuditorDisco");
                Directory.CreateDirectory(AppState.DirReportes);
            }
            return AppState.DirReportes;
        }

        private static string CsvEscape(string s)
        {
            if (s == null) s = "";
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        public static void WriteHistorial(string accion, string rutaX, long bytes, string resultado)
        {
            try
            {
                string path = Path.Combine(GetDirReportes(), "historial.csv");
                bool exists = File.Exists(path);
                using (StreamWriter sw = new StreamWriter(path, true, new UTF8Encoding(true)))
                {
                    if (!exists) sw.WriteLine("\"Fecha\",\"Accion\",\"Ruta\",\"Bytes\",\"Resultado\"");
                    sw.WriteLine(string.Format("{0},{1},{2},{3},{4}",
                        CsvEscape(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")),
                        CsvEscape(accion),
                        CsvEscape(rutaX),
                        CsvEscape(bytes.ToString()),
                        CsvEscape(resultado)));
                }
            }
            catch (Exception ex)
            {
                WriteColored("  No se pudo escribir el historial: " + ex.Message, ConsoleColor.DarkYellow);
            }
        }

        public static bool TestNube(string r)
        {
            foreach (string n in AppState.Nubes)
            {
                if (Proteccion.Dentro(r, n)) return true;
            }
            return false;
        }

        public static Elem ConvertToElemArchivo(Archivo arch)
        {
            string rt = arch.Ruta;
            return new Elem
            {
                Nombre = rt,
                Bytes = arch.Bytes,
                Info = arch.Fecha.ToString("yyyy-MM-dd"),
                Ruta = rt,
                Riesgo = arch.Riesgo,
                Dato = arch,
                Aviso = rt.IndexOf(@":\$Recycle.Bin\", StringComparison.OrdinalIgnoreCase) >= 0
                    ? "Ya está en la Papelera: vacíala desde Archivos basura."
                    : ""
            };
        }

        public static ResultadoLista ShowLista(string titulo, string sub, List<Elem> itemsRaw,
            bool menu = false, bool explorador = false, bool soloVer = false, int indice = 0)
        {
            List<Elem> items = new List<Elem>();
            if (itemsRaw != null) foreach (Elem x in itemsRaw) if (x != null) items.Add(x);
            int n = items.Count;
            if (n == 0)
            {
                ShowTitulo(titulo, sub);
                WriteColored("  No se encontró nada aquí.", ConsoleColor.Green);
                WaitTecla();
                return new ResultadoLista { Accion = AccionLista.Esc, Indice = 0 };
            }

            int cur = Math.Max(0, Math.Min(indice, n - 1));
            int top = 0;
            string aviso = "";
            string medida = "";
            bool selec = !menu && !soloVer;

            while (true)
            {
                int ancho = Console.WindowWidth;
                int alto = Console.WindowHeight;
                string nuevaMedida = ancho + " x " + alto;
                if (nuevaMedida != medida)
                {
                    Console.Clear();
                    Console.CursorVisible = false;
                    medida = nuevaMedida;
                }

                int vis = Math.Max(3, alto - 9);
                if (cur < top) top = cur;
                if (cur >= top + vis) top = cur - vis + 1;

                WriteFila(0, "");
                WriteFila(1, "  " + titulo, ConsoleColor.Cyan);
                WriteFila(2, "  " + sub, ConsoleColor.DarkGray);
                WriteFila(3, "");

                for (int i = 0; i < vis; i++)
                {
                    int j = top + i;
                    int y = 4 + i;
                    if (j >= n) { WriteFila(y, ""); continue; }

                    Elem it = items[j];
                    string marca = !selec ? "" : (it.Riesgo == 2 ? "[-] " : (it.Marcado ? "[x] " : "[ ] "));
                    string cola = !string.IsNullOrEmpty(it.Info) ? "  " + it.Info : "";
                    string tamT = it.Bytes >= 0 ? string.Format("{0,10}  ", FormatTam(it.Bytes)) : "";
                    string gr = it.Grupo != 0 ? string.Format("#{0,-4}", it.Grupo) : "";
                    string pre = (j == cur ? " > " : "   ") + marca + tamT + gr;
                    int esp = ancho - 1 - pre.Length - cola.Length;
                    string fila = pre + FormatCorto(it.Nombre, esp).PadRight(Math.Max(0, esp)) + cola;

                    ConsoleColor color = it.Riesgo == 2 ? ConsoleColor.DarkGray
                        : (it.Marcado ? ConsoleColor.Green
                        : (it.Riesgo == 1 ? ConsoleColor.Yellow
                        : (it.Dir ? ConsoleColor.White : ConsoleColor.Gray)));

                    if (j == cur) WriteFila(y, fila, ConsoleColor.White, ConsoleColor.DarkBlue);
                    else WriteFila(y, fila, color);
                }

                Elem curIt = items[cur];
                int yFoot = 4 + vis;
                WriteFila(yFoot, "");
                string detalle = !string.IsNullOrEmpty(aviso) ? aviso : curIt.Ruta;
                WriteFila(yFoot + 1, "  " + FormatCorto(detalle, ancho - 4), !string.IsNullOrEmpty(aviso) ? ConsoleColor.Yellow : ConsoleColor.DarkCyan);

                if (menu)
                {
                    WriteFila(yFoot + 2, "  ↑↓ mover   Enter elegir   Esc volver", ConsoleColor.DarkGray);
                }
                else if (soloVer)
                {
                    WriteFila(yFoot + 2, string.Format("  {0}/{1}   ↑↓ mover   O abrir ubicación   Esc volver", cur + 1, n), ConsoleColor.DarkGray);
                }
                else
                {
                    List<Elem> mk = new List<Elem>();
                    foreach (Elem x in items) if (x.Marcado) mk.Add(x);
                    WriteFila(yFoot + 2, string.Format("  {0}/{1}   Marcados: {2} ({3})", cur + 1, n, mk.Count, FormatTam(GetSuma(mk))),
                        mk.Count > 0 ? ConsoleColor.Green : ConsoleColor.DarkGray);
                    string ayuda = explorador
                        ? "  Espacio marcar  Enter entrar  ← subir  A todo  N nada  E eliminar  O abrir  Esc volver"
                        : "  Espacio marcar   A todo   N nada   Enter/E eliminar marcados   O abrir ubicación   Esc volver";
                    WriteFila(yFoot + 3, ayuda, ConsoleColor.DarkGray);
                }

                aviso = "";
                ConsoleKey tecla = ReadTecla().Key;
                if (tecla == ConsoleKey.Delete || (tecla == ConsoleKey.Enter && selec && !explorador)) tecla = ConsoleKey.E;
                if (tecla == ConsoleKey.Backspace) tecla = ConsoleKey.LeftArrow;
                if (tecla == ConsoleKey.Spacebar && menu) tecla = ConsoleKey.Enter;

                switch (tecla)
                {
                    case ConsoleKey.UpArrow: cur = cur > 0 ? cur - 1 : n - 1; break;
                    case ConsoleKey.DownArrow: cur = cur < n - 1 ? cur + 1 : 0; break;
                    case ConsoleKey.PageUp: cur = Math.Max(0, cur - vis); break;
                    case ConsoleKey.PageDown: cur = Math.Min(n - 1, cur + vis); break;
                    case ConsoleKey.Home: cur = 0; break;
                    case ConsoleKey.End: cur = n - 1; break;
                    case ConsoleKey.Escape: return new ResultadoLista { Accion = AccionLista.Esc, Indice = cur };
                    case ConsoleKey.Enter:
                        if (menu || explorador) return new ResultadoLista { Accion = AccionLista.Enter, Indice = cur };
                        break;
                    case ConsoleKey.LeftArrow:
                        if (explorador) return new ResultadoLista { Accion = AccionLista.Subir, Indice = cur };
                        break;
                    case ConsoleKey.O:
                        if (!string.IsNullOrEmpty(curIt.Ruta))
                        {
                            try { Process.Start("explorer.exe", "/select,\"" + curIt.Ruta + "\""); } catch { }
                        }
                        break;
                    case ConsoleKey.Spacebar:
                        if (selec)
                        {
                            if (curIt.Riesgo == 2)
                            {
                                aviso = !string.IsNullOrEmpty(curIt.Aviso)
                                    ? curIt.Aviso
                                    : "Protegido: es parte del sistema o una carpeta esencial, no se puede eliminar.";
                            }
                            else
                            {
                                curIt.Marcado = !curIt.Marcado;
                                if (curIt.Marcado && curIt.Riesgo == 1)
                                {
                                    aviso = !string.IsNullOrEmpty(curIt.Aviso)
                                        ? curIt.Aviso
                                        : "Precaución: son datos de programas; podrías perder ajustes o sesiones.";
                                }
                                if (cur < n - 1) cur++;
                            }
                        }
                        break;
                    case ConsoleKey.A:
                        if (selec)
                        {
                            foreach (Elem x in items) if (x.Riesgo == 0 && x.Auto) x.Marcado = true;
                            aviso = "Marcado todo lo seguro (lo amarillo y lo protegido queda fuera).";
                        }
                        break;
                    case ConsoleKey.N:
                        if (selec) foreach (Elem x in items) x.Marcado = false;
                        break;
                    case ConsoleKey.E:
                        if (selec)
                        {
                            bool alguno = false;
                            foreach (Elem x in items) if (x.Marcado) { alguno = true; break; }
                            if (alguno) return new ResultadoLista { Accion = AccionLista.Eliminar, Indice = cur };
                            aviso = "Primero marca algo con la barra espaciadora.";
                        }
                        break;
                }
            }
        }

        public static int ShowMenu(string titulo, string sub, IEnumerable<string> opciones, int indice = 0)
        {
            List<Elem> its = new List<Elem>();
            foreach (string o in opciones) its.Add(new Elem { Nombre = o, Bytes = -1 });
            ResultadoLista r = ShowLista(titulo, sub, its, true, false, false, indice);
            return r.Accion == AccionLista.Esc ? -1 : r.Indice;
        }
    }
}
