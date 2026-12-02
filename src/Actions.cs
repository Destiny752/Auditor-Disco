using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace AuditorDisco
{
    internal static class Actions
    {
        public static Analisis StartAnalisis(string r, string titulo = "Analizando")
        {
            Analisis an = new Analisis();
            Tui.ShowTitulo(titulo + " " + r, "Solo lectura. Pulsa Esc para cancelar.");
            int y = Console.CursorTop;
            an.Iniciar(r, AppState.Tipos);
            string giro = "|/-\\";
            int i = 0;
            while (!an.Fin)
            {
                Tui.WriteFila(y, string.Format("  {0}  {1:N0} archivos   {2:N0} carpetas   {3}",
                    giro[i++ % 4], an.NArchivos, an.NCarpetas, Tui.FormatTam(an.Bytes)), ConsoleColor.White);
                Tui.WriteFila(y + 1, "  " + Tui.FormatCorto(an.Actual, Console.WindowWidth - 4), ConsoleColor.DarkGray);
                Thread.Sleep(120);
                if (Tui.TestTecla() && Tui.ReadTecla().Key == ConsoleKey.Escape) an.Cancelar = true;
            }
            if (an.Cancelar) return null;
            if (!string.IsNullOrEmpty(an.Falla))
            {
                Console.WriteLine();
                Tui.WriteColored("  Error en el análisis: " + an.Falla, ConsoleColor.Red);
                Tui.WaitTecla();
                return null;
            }
            return an;
        }

        public static string ResolveObjetivo(string t)
        {
            if (!string.IsNullOrEmpty(t) && Regex.IsMatch(t, "^[A-Za-z]:$")) t += "\\";
            if (!string.IsNullOrEmpty(t) && Directory.Exists(t))
            {
                string full = Path.GetFullPath(t);
                string real = Ops.RutaReal(full);
                if (!string.IsNullOrEmpty(real)) return real;
            }
            Tui.WriteColored("  La carpeta no existe o no se puede abrir: " + t, ConsoleColor.Red);
            Tui.WaitTecla();
            return null;
        }

        public static string SelectObjetivo()
        {
            List<DriveInfo> d = new List<DriveInfo>();
            foreach (DriveInfo di in DriveInfo.GetDrives())
            {
                if (di.IsReady && (di.DriveType == DriveType.Fixed || di.DriveType == DriveType.Removable)) d.Add(di);
            }

            List<string> op = new List<string>();
            foreach (DriveInfo x in d)
            {
                double frac = x.TotalSize > 0 ? (double)(x.TotalSize - x.TotalFreeSpace) / x.TotalSize : 0.0;
                op.Add(string.Format("{0}  {1,-18} {2}  {3} libres de {4}",
                    x.Name,
                    Tui.FormatCorto(x.VolumeLabel, 18),
                    Tui.GetBarra(frac, 20),
                    Tui.FormatTam(x.TotalFreeSpace),
                    Tui.FormatTam(x.TotalSize)));
            }
            op.Add("Mi carpeta de usuario  (" + AppState.Perfil + ")");
            op.Add("Otra carpeta (escribir la ruta)");

            int i = Tui.ShowMenu("¿Qué quieres analizar?", "Elige un disco o una carpeta", op);
            if (i < 0) return null;
            if (i < d.Count) return d[i].Name;
            if (i == d.Count) return AppState.Perfil;

            Tui.ShowTitulo("Otra carpeta");
            string t = Tui.ReadTexto("Ruta completa:").Trim().Trim('"');
            if (string.IsNullOrEmpty(t)) return null;
            return ResolveObjetivo(t);
        }

        public static bool ConfirmAnalisis()
        {
            if (AppState.Analisis != null) return true;
            if (string.IsNullOrEmpty(AppState.Objetivo))
            {
                AppState.Objetivo = SelectObjetivo();
                if (string.IsNullOrEmpty(AppState.Objetivo)) return false;
            }
            AppState.Analisis = StartAnalisis(AppState.Objetivo);
            AppState.FechaAnalisis = DateTime.Now;
            return AppState.Analisis != null;
        }

        public static long GetCapPapelera(string unidad)
        {
            long cached;
            if (AppState.CapPapelera.TryGetValue(unidad, out cached)) return cached;

            long cap = -1;
            try
            {
                DriveInfo di = new DriveInfo(unidad);
                if (di.DriveType != DriveType.Fixed)
                {
                    cap = 0;
                }
                else
                {
                    string dl = unidad.Substring(0, 2);
                    using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT DeviceID FROM Win32_Volume WHERE DriveLetter='" + dl + "'"))
                    {
                        foreach (ManagementObject v in s.Get())
                        {
                            object devObj = v["DeviceID"];
                            if (devObj == null) continue;
                            Match m = Regex.Match(devObj.ToString(), @"\{[^}]+\}");
                            if (m.Success)
                            {
                                using (RegistryKey q = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + m.Value))
                                {
                                    if (q != null)
                                    {
                                        object nuke = q.GetValue("NukeOnDelete");
                                        object maxC = q.GetValue("MaxCapacity");
                                        if (nuke != null && Convert.ToInt32(nuke) == 1) cap = 0;
                                        else if (maxC != null) cap = Convert.ToInt64(maxC) * 1024L * 1024L;
                                    }
                                }
                            }
                            break;
                        }
                    }
                }
            }
            catch { }

            AppState.CapPapelera[unidad] = cap;
            return cap;
        }

        public static bool TestPapelera(Elem it)
        {
            string r = it.Ruta;
            if (string.IsNullOrEmpty(r) || r.StartsWith(@"\\") || r.Length >= 248) return false;
            if (Regex.IsMatch(r, @"[ .](\\|$)") || r.Length < 3) return false;
            long cap = GetCapPapelera(r.Substring(0, 3));
            if (cap == 0) return false;
            if (cap > 0 && it.Bytes > cap) return false;
            return true;
        }

        public static int GetRiesgoReal(string r)
        {
            string real = Ops.RutaReal(r);
            int n = Proteccion.Evaluar(r);
            if (!string.IsNullOrEmpty(real) && !string.Equals(real, r, StringComparison.OrdinalIgnoreCase))
            {
                n = Math.Max(n, Proteccion.Evaluar(real));
            }
            return n;
        }

        public static List<Elem> RemoveAnidados(List<Elem> lista)
        {
            List<Elem> dirs = new List<Elem>();
            foreach (Elem x in lista) if (x.Dir) dirs.Add(x);

            List<Elem> res = new List<Elem>();
            foreach (Elem x in lista)
            {
                bool dentro = false;
                foreach (Elem d in dirs)
                {
                    if (!string.Equals(d.Ruta, x.Ruta, StringComparison.OrdinalIgnoreCase) && Proteccion.Dentro(x.Ruta, d.Ruta))
                    {
                        dentro = true;
                        break;
                    }
                }
                if (!dentro) res.Add(x);
            }
            return res;
        }

        public static void ShowResumen(List<Elem> l, string destino, ConsoleColor color)
        {
            Tui.WriteColored(string.Format("  {0} elemento(s), {1}  →  {2}", l.Count, Tui.FormatTam(Tui.GetSuma(l)), destino), color);
            Console.WriteLine();

            List<Elem> ord = new List<Elem>(l);
            ord.Sort(delegate(Elem a, Elem b) { return b.Bytes.CompareTo(a.Bytes); });

            int max = Math.Max(5, Console.WindowHeight - 14);
            int limit = Math.Min(max, ord.Count);
            for (int i = 0; i < limit; i++)
            {
                Elem x = ord[i];
                string ic = x.Dir ? "[carpeta] " : "";
                Tui.WriteColored(string.Format("  {0,10}  {1}", Tui.FormatTam(x.Bytes), Tui.FormatCorto(ic + x.Ruta, Console.WindowWidth - 16)),
                    x.Riesgo == 1 ? ConsoleColor.Yellow : ConsoleColor.Gray);
            }
            if (l.Count > max) Tui.WriteColored(string.Format("              ... y {0} más", l.Count - max), ConsoleColor.DarkGray);
        }

        public static List<Elem> InvokeEliminar(List<Elem> items, bool vacias = false, Analisis analisis = null)
        {
            List<Elem> marcados = new List<Elem>();
            foreach (Elem x in items) if (x != null && x.Marcado) marcados.Add(x);

            List<Elem> ok = new List<Elem>();
            List<Elem> no = new List<Elem>();
            foreach (Elem x in RemoveAnidados(marcados))
            {
                x.Riesgo = GetRiesgoReal(x.Ruta);
                if (x.Riesgo == 2) { x.Marcado = false; no.Add(x); }
                else ok.Add(x);
            }

            Tui.ShowTitulo("Confirmar eliminación");
            if (no.Count > 0) Tui.WriteColored(string.Format("  {0} elemento(s) protegido(s) se omiten.", no.Count), ConsoleColor.DarkYellow);
            if (ok.Count == 0) { Console.WriteLine("  No queda nada que eliminar."); Tui.WaitTecla(); return new List<Elem>(); }

            List<Elem> bin = new List<Elem>();
            List<Elem> def = new List<Elem>();
            if (vacias)
            {
                def.AddRange(ok);
            }
            else
            {
                foreach (Elem x in ok)
                {
                    if (TestPapelera(x)) bin.Add(x);
                    else def.Add(x);
                }
            }

            if (bin.Count > 0)
            {
                ShowResumen(bin, "PAPELERA (recuperable)", ConsoleColor.Cyan);
                int nube = 0;
                int riesgo1 = 0;
                foreach (Elem x in bin)
                {
                    if (Tui.TestNube(x.Ruta)) nube++;
                    if (x.Riesgo == 1) riesgo1++;
                }
                if (nube > 0)
                {
                    Console.WriteLine();
                    Tui.WriteColored(string.Format("  Atención: {0} están en OneDrive; también se borrarán de la nube y de tus otros equipos.", nube), ConsoleColor.Yellow);
                }
                bool si;
                if (riesgo1 > 0)
                {
                    Console.WriteLine();
                    Tui.WriteColored("  Atención: lo amarillo son datos de programas; podrías perder ajustes, sesiones o partidas.", ConsoleColor.Yellow);
                    si = Tui.ReadPalabra("¿Seguro?");
                }
                else
                {
                    si = Tui.ReadSiNo("¿Estás dispuesto a enviar esto a la Papelera?");
                }
                if (!si) { bin.Clear(); Tui.WriteColored("  Cancelado, no se tocó nada.", ConsoleColor.DarkGray); }
            }

            if (def.Count > 0)
            {
                Console.WriteLine();
                if (vacias)
                {
                    ShowResumen(def, "se quitan (carpetas sin ningún archivo)", ConsoleColor.Cyan);
                    if (!Tui.ReadSiNo("¿Estás dispuesto a eliminar estas carpetas vacías?")) def.Clear();
                }
                else
                {
                    ShowResumen(def, "DEFINITIVO: no caben en la Papelera o la unidad no tiene", ConsoleColor.Red);
                    int nube = 0;
                    foreach (Elem x in def) if (Tui.TestNube(x.Ruta)) nube++;
                    if (nube > 0) Tui.WriteColored("  Atención: hay elementos de OneDrive; también se borrarán de la nube.", ConsoleColor.Yellow);
                    if (!Tui.ReadPalabra("Esto NO se podrá recuperar."))
                    {
                        def.Clear();
                        Tui.WriteColored("  Cancelado, no se borró nada definitivamente.", ConsoleColor.DarkGray);
                    }
                }
            }

            if (bin.Count + def.Count == 0) { Tui.WaitTecla(); return new List<Elem>(); }

            Console.WriteLine();
            List<Elem> hechos = new List<Elem>();
            long sb = 0, sd = 0;
            List<string> fallos = new List<string>();
            HashSet<Elem> binSet = new HashSet<Elem>(bin);

            List<Elem> todos = new List<Elem>();
            todos.AddRange(bin);
            todos.AddRange(def);

            foreach (Elem x in todos)
            {
                bool esBin = binSet.Contains(x);
                string motivo = "";
                if (!Ops.Existe(x.Ruta))
                {
                    motivo = "ya no existe";
                }
                else if (!x.Dir && x.Dato is Archivo)
                {
                    Archivo da = (Archivo)x.Dato;
                    try
                    {
                        FileInfo fi = new FileInfo(x.Ruta);
                        if (fi.Exists && (fi.Length != da.Tam || fi.LastWriteTimeUtc.ToFileTimeUtc() != da.Escrito))
                        {
                            motivo = "cambió desde el análisis";
                        }
                    }
                    catch { }
                }

                if (string.IsNullOrEmpty(motivo))
                {
                    if (vacias)
                    {
                        if (!Ops.BorrarVacia(x.Ruta)) motivo = "ya no está vacía o sin permiso";
                    }
                    else if (esBin)
                    {
                        int cod = Ops.APapelera(x.Ruta);
                        if (cod == -1) motivo = "cancelado";
                        else if (cod != 0) motivo = "en uso o sin permiso (código " + cod + ")";
                    }
                    else
                    {
                        if (!Ops.BorrarDefinitivo(x.Ruta)) motivo = "en uso o sin permiso";
                    }
                    if (string.IsNullOrEmpty(motivo) && Ops.Existe(x.Ruta)) motivo = "no se pudo eliminar";
                }

                string acc = vacias ? "Carpeta vacía" : (esBin ? "Papelera" : "Definitivo");
                if (!string.IsNullOrEmpty(motivo))
                {
                    fallos.Add(x.Ruta + "  (" + motivo + ")");
                    Tui.WriteHistorial(acc, x.Ruta, x.Bytes, "FALLO: " + motivo);
                    continue;
                }

                Tui.WriteHistorial(acc, x.Ruta, x.Bytes, "OK");
                if (esBin) sb += x.Bytes; else sd += x.Bytes;
                hechos.Add(x);

                if (analisis != null)
                {
                    if (x.Dato is Archivo) analisis.Quitar((Archivo)x.Dato);
                    else if (x.Dato is Carpeta) analisis.Quitar((Carpeta)x.Dato);
                }
            }

            if (hechos.Count > 0 && analisis != AppState.Analisis) AppState.Analisis = null;
            AppState.Liberado += sd;
            Tui.WriteColored("  Eliminados: " + hechos.Count, ConsoleColor.Green);
            if (sb > 0) Tui.WriteColored(string.Format("  {0} en la Papelera: el espacio se libera al vaciarla (Archivos basura > PAPELERA).", Tui.FormatTam(sb)), ConsoleColor.Cyan);
            if (sd > 0) Tui.WriteColored(string.Format("  {0} liberados.", Tui.FormatTam(sd)), ConsoleColor.Green);
            int fLim = Math.Min(10, fallos.Count);
            for (int i = 0; i < fLim; i++) Tui.WriteColored("  No eliminado: " + fallos[i], ConsoleColor.DarkYellow);
            if (fallos.Count > 10) Tui.WriteColored(string.Format("  ... y {0} más (ver historial)", fallos.Count - 10), ConsoleColor.DarkYellow);
            Tui.WaitTecla();
            return hechos;
        }

        public static void ShowYEliminar(string titulo, string sub, List<Elem> items, bool vacias = false,
            Action<List<Elem>> antesDeBorrar = null, Analisis analisis = null)
        {
            if (analisis == null) analisis = AppState.Analisis;
            List<Elem> lista = new List<Elem>(items);
            int idx = 0;
            while (true)
            {
                ResultadoLista r = Tui.ShowLista(titulo, sub, lista, false, false, false, idx);
                if (r.Accion != AccionLista.Eliminar) return;
                idx = r.Indice;
                if (antesDeBorrar != null) antesDeBorrar(lista);
                List<Elem> h = InvokeEliminar(lista, vacias, analisis);
                if (h.Count > 0)
                {
                    List<Elem> quedan = new List<Elem>();
                    foreach (Elem x in lista) if (Ops.Existe(x.Ruta)) quedan.Add(x);
                    lista = quedan;
                    if (lista.Count == 0) return;
                }
            }
        }

        public static List<BasuraDef> GetBasura()
        {
            string L = AppState.Local;
            string W = AppState.Win;
            List<BasuraDef> res = new List<BasuraDef>();

            Action<string, string, double, string, bool, string, string, bool> addB =
                delegate(string cat, string dir, double dias, string patron, bool rec, string proc, string nota, bool sistema)
                {
                    if (sistema && !AppState.Admin) return;
                    if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
                    string real = Ops.RutaReal(dir);
                    if (string.IsNullOrEmpty(real) || !string.Equals(real.TrimEnd('\\'), dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;
                    res.Add(new BasuraDef { Cat = cat, Dir = dir, Dias = dias, Patron = patron, Rec = rec, Proc = proc, Nota = nota });
                };

            addB("Temporales", Path.Combine(L, "Temp"), 3, "", true, "", "más de 3 días", false);
            addB("Temporales", Path.Combine(W, "Temp"), 3, "", true, "", "más de 3 días", true);
            addB("Informes de error", Path.Combine(L, "CrashDumps"), 0, "", true, "", "", false);

            string progData = Environment.GetEnvironmentVariable("ProgramData") ?? "";
            foreach (string s in new[] { "ReportArchive", "ReportQueue" })
            {
                addB("Informes de error", Path.Combine(L, @"Microsoft\Windows\WER\" + s), 0, "", true, "", "", false);
                if (!string.IsNullOrEmpty(progData))
                    addB("Informes de error", Path.Combine(progData, @"Microsoft\Windows\WER\" + s), 0, "", true, "", "", true);
            }

            addB("Volcados de memoria", Path.Combine(W, "Minidump"), 0, @"\.dmp$", true, "", "", true);
            addB("Volcados de memoria", Path.Combine(W, "LiveKernelReports"), 0, @"\.dmp$", true, "", "", true);
            addB("Volcados de memoria", W, 0, @"^MEMORY\.DMP$", false, "", "solo MEMORY.DMP", true);
            addB("Windows Update", Path.Combine(W, @"SoftwareDistribution\Download"), 0, "", true, "", "descargas de actualizaciones", true);
            addB("Registros Windows", Path.Combine(W, @"Logs\CBS"), 7, @"\.(log|cab)$", false, "", "más de 7 días", true);
            addB("Registros Windows", Path.Combine(W, @"Logs\DISM"), 7, @"\.log$", false, "", "más de 7 días", true);
            addB("Miniaturas", Path.Combine(L, @"Microsoft\Windows\Explorer"), 0, @"^(thumb|icon)cache_.*\.db$", false, "", "Windows las regenera", false);

            foreach (string s in new[] { "D3DSCache", @"NVIDIA\DXCache", @"NVIDIA\GLCache", @"AMD\DxCache" })
            {
                addB("Caché gráfica", Path.Combine(L, s), 0, "", true, "", "", false);
            }
            addB("Caché de Internet", Path.Combine(L, @"Microsoft\Windows\INetCache\IE"), 0, "", true, "", "", false);

            string[][] browsers = new[]
            {
                new[] { "Chrome", Path.Combine(L, @"Google\Chrome\User Data"), "chrome" },
                new[] { "Edge", Path.Combine(L, @"Microsoft\Edge\User Data"), "msedge" },
                new[] { "Brave", Path.Combine(L, @"BraveSoftware\Brave-Browser\User Data"), "brave" },
                new[] { "Vivaldi", Path.Combine(L, @"Vivaldi\User Data"), "vivaldi" }
            };
            Regex rxProfile = new Regex(@"^(Default|Profile \d+|Guest Profile)$");
            foreach (string[] b in browsers)
            {
                if (!Directory.Exists(b[1])) continue;
                try
                {
                    foreach (string pf in Directory.GetDirectories(b[1]))
                    {
                        string name = Path.GetFileName(pf);
                        if (!rxProfile.IsMatch(name)) continue;
                        foreach (string s in new[] { "Cache", "Code Cache", "GPUCache" })
                            addB("Caché de " + b[0], Path.Combine(pf, s), 0, "", true, b[2], "", false);
                    }
                }
                catch { }
                addB("Caché de " + b[0], Path.Combine(b[1], "ShaderCache"), 0, "", true, b[2], "", false);
            }

            foreach (string o in new[] { "Opera Stable", "Opera GX Stable" })
            {
                foreach (string s in new[] { "Cache", "Code Cache", "GPUCache" })
                {
                    addB("Caché de Opera", Path.Combine(L, @"Opera Software\" + o + "\\" + s), 0, "", true, "opera", "", false);
                    addB("Caché de Opera", Path.Combine(L, @"Opera Software\" + o + @"\Default\" + s), 0, "", true, "opera", "", false);
                }
            }

            string ffDir = Path.Combine(L, @"Mozilla\Firefox\Profiles");
            if (Directory.Exists(ffDir))
            {
                try
                {
                    foreach (string pf in Directory.GetDirectories(ffDir))
                    {
                        foreach (string s in new[] { "cache2", "startupCache" })
                            addB("Caché de Firefox", Path.Combine(pf, s), 0, "", true, "firefox", "", false);
                    }
                }
                catch { }
            }

            foreach (string s in new[] { "Cache", "Code Cache", "GPUCache" })
            {
                addB("Caché de Discord", Path.Combine(AppState.Roaming, @"discord\" + s), 0, "", true, "Discord", "", false);
            }

            return res;
        }

        public static List<Elem> GetElemBasura()
        {
            List<Elem> res = new List<Elem>();
            HashSet<string> abiertos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Process p in Process.GetProcesses()) abiertos.Add(p.ProcessName);

            foreach (BasuraDef b in GetBasura())
            {
                Limpieza m = Ops.Limpiar(b.Dir, b.Patron, b.Rec, b.Dias, true);
                if (m.Bytes < 1) continue;
                bool run = !string.IsNullOrEmpty(b.Proc) && abiertos.Contains(b.Proc);
                string nota = run ? "ABIERTO" : (b.Nota ?? "");
                res.Add(new Elem
                {
                    Nombre = string.Format("{0,-20} {1}", b.Cat, b.Dir),
                    Bytes = m.Bytes,
                    Info = string.Format("{0} {1,9:N0} arch.", nota, m.Cuenta),
                    Ruta = b.Dir,
                    Riesgo = run ? 2 : 0,
                    Dato = b,
                    Dir = true,
                    Aviso = run ? string.Format("Cierra {0} por completo y vuelve a entrar en esta pantalla.", b.Proc) : ""
                });
            }

            if (AppState.Admin)
            {
                string ent = Path.Combine(AppState.Win, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache");
                if (Directory.Exists(ent))
                {
                    Limpieza m = Ops.Limpiar(ent, "", true, 0, true);
                    if (m.Bytes > 0)
                    {
                        res.Add(new Elem
                        {
                            Nombre = string.Format("{0,-20} {1}", "Optim. de entrega", ent),
                            Bytes = m.Bytes,
                            Info = string.Format("{0,9:N0} arch.", m.Cuenta),
                            Ruta = ent,
                            Dato = "DO",
                            Dir = true
                        });
                    }
                }
            }

            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                if (!d.IsReady || d.DriveType != DriveType.Fixed) continue;
                long[] q = Ops.Papelera(d.Name);
                if (q[1] > 0)
                {
                    res.Add(new Elem
                    {
                        Nombre = string.Format("{0,-20} {1}", "PAPELERA", d.Name),
                        Bytes = q[0],
                        Info = string.Format("revísala antes {0,9:N0} elem.", q[1]),
                        Ruta = d.Name + "$Recycle.Bin",
                        Riesgo = 1,
                        Auto = false,
                        Dato = "PAP",
                        Dir = true,
                        Aviso = "Incluye lo que hayas enviado desde esta herramienta. Vaciarla no se puede deshacer."
                    });
                }
            }
            return res;
        }

        public static bool InvokeBasura(List<Elem> l)
        {
            Tui.ShowTitulo("Confirmar limpieza");
            ShowResumen(l, "BORRADO DEFINITIVO de su contenido", ConsoleColor.Red);
            bool hasPap = false;
            foreach (Elem x in l) if ("PAP".Equals(x.Dato as string)) { hasPap = true; break; }
            bool si = hasPap
                ? Tui.ReadPalabra("Vaciar la Papelera NO se puede deshacer.")
                : Tui.ReadSiNo("¿Estás dispuesto a eliminar el contenido de estas carpetas?");
            if (!si)
            {
                Tui.WriteColored("  Cancelado, no se tocó nada.", ConsoleColor.DarkGray);
                Tui.WaitTecla();
                return false;
            }
            Console.WriteLine();
            ClearBasura(l);
            return true;
        }

        public static void ClearBasura(List<Elem> l)
        {
            long tot = 0;
            foreach (Elem x in l)
            {
                string res = "OK";
                long n = 0;
                try
                {
                    string ds = x.Dato as string;
                    if (ds == "PAP")
                    {
                        string u = x.Ruta.Substring(0, 3);
                        int cod = Ops.VaciarPapelera(u);
                        long[] q = Ops.Papelera(u);
                        n = Math.Max(0L, x.Bytes - q[0]);
                        if (q[1] > 0) res = "Parcial (código " + cod + ")";
                    }
                    else if (ds == "DO")
                    {
                        List<string> parados = StopServicesIfRunning("dosvc");
                        try
                        {
                            Limpieza m = Ops.Limpiar(x.Ruta, "", true, 0, false);
                            n = m.Bytes;
                            if (m.Fallos > 0) res = "Parcial: " + m.Fallos + " en uso";
                        }
                        finally { StartServices(parados); }
                    }
                    else if (x.Dato is BasuraDef)
                    {
                        BasuraDef b = (BasuraDef)x.Dato;
                        if (!string.IsNullOrEmpty(b.Proc) && Process.GetProcessesByName(b.Proc).Length > 0)
                        {
                            res = "Omitido: el programa está abierto";
                        }
                        else
                        {
                            List<string> parados = b.Cat == "Windows Update" ? StopServicesIfRunning("wuauserv", "bits") : new List<string>();
                            try
                            {
                                Limpieza m = Ops.Limpiar(b.Dir, b.Patron, b.Rec, b.Dias, false);
                                n = m.Bytes;
                                if (m.Fallos > 0) res = "Parcial: " + m.Fallos + " en uso";
                            }
                            finally { StartServices(parados); }
                        }
                    }
                }
                catch (Exception ex)
                {
                    res = "FALLO: " + ex.Message;
                }

                tot += n;
                Tui.WriteHistorial("Basura (definitivo)", x.Ruta, n, res);
                Tui.WriteColored(string.Format("  {0,10}  {1}  {2}", Tui.FormatTam(n), Tui.FormatCorto(x.Ruta, 60), res),
                    res == "OK" ? ConsoleColor.Green : ConsoleColor.DarkYellow);
            }

            AppState.Liberado += tot;
            AppState.Analisis = null;
            Console.WriteLine();
            Tui.WriteColored("  Liberado: " + Tui.FormatTam(tot), ConsoleColor.Green);
            Tui.WaitTecla();
        }

        private static List<string> StopServicesIfRunning(params string[] names)
        {
            List<string> parados = new List<string>();
            foreach (string sv in names)
            {
                try
                {
                    using (ServiceController sc = new ServiceController(sv))
                    {
                        if (sc.Status == ServiceControllerStatus.Running)
                        {
                            sc.Stop();
                            sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(15));
                            parados.Add(sv);
                        }
                    }
                }
                catch { }
            }
            return parados;
        }

        private static void StartServices(List<string> names)
        {
            foreach (string sv in names)
            {
                try
                {
                    using (ServiceController sc = new ServiceController(sv)) { sc.Start(); }
                }
                catch { }
            }
        }

        public static List<GrupoAuto> GetGruposAuto(List<Elem> elems)
        {
            string[][] def = new[]
            {
                new[] { "Archivos temporales", @"^Temporales$", "Restos de programas e instalaciones, de más de 3 días. Nadie los usa ya." },
                new[] { "Caché de navegadores", @"^Caché de (Chrome|Edge|Brave|Vivaldi|Opera|Firefox|Internet)$", "Alguna web tardará un poco más la primera vez. No cierra sesiones ni borra contraseñas o historial." },
                new[] { "Caché de Discord", @"^Caché de Discord$", "Las imágenes se vuelven a descargar. Tus mensajes y tu cuenta no se tocan." },
                new[] { "Miniaturas", @"^Miniaturas$", "Windows las vuelve a crear al abrir las carpetas. Tus fotos no se tocan." },
                new[] { "Informes de error", @"^Informes de error$", "Datos de programas que fallaron. Solo sirven para diagnosticar esos fallos." },
                new[] { "Volcados de memoria", @"^Volcados de memoria$", "Copias de la memoria tras un pantallazo azul. Solo sirven para diagnosticarlo." },
                new[] { "Registros de Windows", @"^Registros Windows$", "Anotaciones de mantenimiento, de más de 7 días." },
                new[] { "Optimización de entrega", @"^DO$", "Trozos de actualizaciones guardados para otros equipos. Se bajan otra vez si hacen falta." }
            };

            List<GrupoAuto> res = new List<GrupoAuto>();
            foreach (string[] d in def)
            {
                Regex rx = new Regex(d[1]);
                List<Elem> els = new List<Elem>();
                foreach (Elem x in elems)
                {
                    if (x == null) continue;
                    string cat = x.Dato is string ? (string)x.Dato : ((BasuraDef)x.Dato).Cat;
                    if (rx.IsMatch(cat)) els.Add(x);
                }
                if (els.Count == 0) continue;

                List<Elem> listos = new List<Elem>();
                HashSet<string> abiertos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (Elem x in els)
                {
                    if (x.Riesgo == 0) listos.Add(x);
                    else if (x.Dato is BasuraDef && !string.IsNullOrEmpty(((BasuraDef)x.Dato).Proc))
                        abiertos.Add(((BasuraDef)x.Dato).Proc);
                }

                res.Add(new GrupoAuto
                {
                    Nombre = d[0],
                    Texto = d[2],
                    Elems = listos,
                    Bytes = Tui.GetSuma(listos),
                    Abiertos = new List<string>(abiertos)
                });
            }
            return res;
        }
    }
}
