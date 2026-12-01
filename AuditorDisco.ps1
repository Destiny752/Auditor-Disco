<#
.SYNOPSIS
    Auditor de Disco: analiza el espacio, encuentra archivos pesados, basura, duplicados,
    archivos antiguos y carpetas vacías, y elimina solo lo que tú marques y confirmes.
.DESCRIPTION
    - Basura (temporales, cachés): borrado definitivo.
    - Archivos personales: van a la Papelera de reciclaje.
    - Las carpetas del sistema están bloqueadas y no se pueden marcar.
    - Cada eliminación queda registrada en Reportes\historial.csv
.EXAMPLE
    .\AuditorDisco.ps1
.EXAMPLE
    .\AuditorDisco.ps1 -Ruta D:\
#>
[CmdletBinding()]
param([string]$Ruta)

$script:CodigoMotor = @'
// Motor nativo de AuditorDisco: analisis rapido, hash y borrado. Compatible con C# 5.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace AuditorDisco
{
    internal static class Nat
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct FindData
        {
            public uint Attr;
            public uint CreLo, CreHi, AccLo, AccHi, WriLo, WriHi;
            public uint SizeHi, SizeLo, Tag, Res1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string Alt;
            public long Size { get { return ((long)SizeHi << 32) | SizeLo; } }
            public long Write { get { return ((long)WriHi << 32) | WriLo; } }
            public long Create { get { return ((long)CreHi << 32) | CreLo; } }
            public bool IsDir { get { return (Attr & 0x10) != 0; } }
            // Enlaces simbolicos y puntos de montaje (no los marcadores de OneDrive).
            public bool IsLink { get { return (Attr & 0x400) != 0 && (Tag & 0x20000000) != 0; } }
            public bool IsReparse { get { return (Attr & 0x400) != 0; } }
            // Archivo "solo en la nube": leerlo lo descargaria.
            public bool IsCloud { get { return (Attr & (0x400000 | 0x40000 | 0x1000)) != 0; } }
        }
        [StructLayout(LayoutKind.Sequential)]
        public struct FileInfoH
        {
            public uint Attr, c1, c2, a1, a2, w1, w2, Vol, SizeHi, SizeLo, Links, IdxHi, IdxLo;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct ShOp
        {
            public IntPtr hwnd; public uint func;
            public string from; public string to;
            public ushort flags; public int aborted;
            public IntPtr map; public string title;
        }
        [StructLayout(LayoutKind.Sequential)]
        public struct BinInfo { public int cb; public long size; public long count; }

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr FindFirstFileExW(string p, int level, out FindData d, int op, IntPtr f, int flags);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool FindNextFileW(IntPtr h, out FindData d);
        [DllImport("kernel32")] public static extern bool FindClose(IntPtr h);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool DeleteFileW(string p);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool RemoveDirectoryW(string p);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SetFileAttributesW(string p, uint a);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern uint GetFileAttributesW(string p);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern uint GetCompressedFileSizeW(string p, out uint hi);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern SafeFileHandle CreateFileW(string p, uint acc, uint share, IntPtr s, uint disp, uint fl, IntPtr t);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, System.Text.StringBuilder b, uint n, uint f);
        [DllImport("kernel32", SetLastError = true)]
        public static extern bool GetFileInformationByHandle(SafeFileHandle h, out FileInfoH i);
        [DllImport("kernel32")] public static extern IntPtr GetConsoleWindow();
        [DllImport("shell32", CharSet = CharSet.Unicode)] public static extern int SHFileOperationW(ref ShOp op);
        [DllImport("shell32", CharSet = CharSet.Unicode)] public static extern int SHQueryRecycleBinW(string root, ref BinInfo i);
        [DllImport("shell32", CharSet = CharSet.Unicode)] public static extern int SHEmptyRecycleBinW(IntPtr h, string root, uint f);
        [DllImport("ntdll")] public static extern sbyte RtlSetProcessPlaceholderCompatibilityMode(sbyte m);

        public static string Long(string p)
        {
            if (p.StartsWith(@"\\?\")) return p;
            if (p.StartsWith(@"\\")) return @"\\?\UNC\" + p.Substring(2);
            return @"\\?\" + p;
        }
        public static string Join(string a, string b) { return a.EndsWith("\\") ? a + b : a + "\\" + b; }

        // ok=false si la carpeta no se pudo leer completa.
        public static List<FindData> List(string dir, out bool ok)
        {
            List<FindData> r = new List<FindData>();
            FindData d;
            IntPtr h = FindFirstFileExW(Join(Long(dir), "*"), 1, out d, 0, IntPtr.Zero, 2);
            if (h == new IntPtr(-1)) { ok = Marshal.GetLastWin32Error() == 2; return r; }
            try
            {
                do { if (d.Name != "." && d.Name != "..") r.Add(d); } while (FindNextFileW(h, out d));
                ok = Marshal.GetLastWin32Error() == 18;
            }
            finally { FindClose(h); }
            return r;
        }
    }

    public class Carpeta
    {
        public string Nombre; public Carpeta Padre;
        public List<Carpeta> Hijas = new List<Carpeta>();
        public List<Archivo> Archivos = new List<Archivo>();
        public long Total; public long Cuenta;
        public int Riesgo; public bool Error; public bool ConEnlaces;
        public string Ruta { get { return Padre == null ? Nombre : Nat.Join(Padre.Ruta, Nombre); } }
    }

    public class Archivo
    {
        public string Nombre; public Carpeta Dir; public long Bytes; public long Tam; public long Escrito; public bool Nube;
        public string Ruta { get { return Nat.Join(Dir.Ruta, Nombre); } }
        public DateTime Fecha { get { try { return DateTime.FromFileTime(Escrito); } catch { return DateTime.MinValue; } } }
        public int Riesgo { get { return Dir.Riesgo == 2 ? Proteccion.Evaluar(Ruta) : Dir.Riesgo; } }
    }

    public class Grupo { public string Nombre; public long Bytes; public long Cuenta; }

    // 0 = normal, 1 = precaucion, 2 = bloqueado
    public static class Proteccion
    {
        public static List<string> Bloqueados = new List<string>();
        public static List<string> Precaucion = new List<string>();
        public static List<string> Exactos = new List<string>();
        public static string Usuarios = "", Perfil = "";
        static readonly HashSet<string> Raiz = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "$Recycle.Bin","System Volume Information","Recovery","Boot","EFI","$WinREAgent","$SysReset","$WINDOWS.~BT","$Windows.~WS",
            "Config.Msi","PerfLogs","WindowsApps","WpSystem","Windows.old","Windows","bootmgr","BOOTNXT","BOOTSECT.BAK","pagefile.sys","hiberfil.sys",
            "swapfile.sys","DumpStack.log","DumpStack.log.tmp","Documents and Settings","inetpub" };

        public static bool Dentro(string p, string r)
        {
            if (string.IsNullOrEmpty(r)) return false;
            r = r.TrimEnd('\\'); p = p.TrimEnd('\\');
            return p.Length == r.Length ? p.Equals(r, StringComparison.OrdinalIgnoreCase)
                : p.Length > r.Length && p[r.Length] == '\\' && p.StartsWith(r, StringComparison.OrdinalIgnoreCase);
        }
        public static int Evaluar(string p)
        {
            if (string.IsNullOrEmpty(p)) return 2;
            if (p.TrimEnd('\\').Length <= 2) return 2;
            if (p.Length > 3 && p[1] == ':')
            {
                string[] s = p.Substring(3).Split('\\');
                if (Raiz.Contains(s[0])) return 2;
            }
            foreach (string b in Bloqueados) if (Dentro(p, b) || Dentro(b, p)) return 2;
            foreach (string e in Exactos) if (Dentro(e, p)) return 2;
            foreach (string c in Precaucion) if (p.TrimEnd('\\').Length < c.TrimEnd('\\').Length && Dentro(c, p)) return 2;
            if (Perfil.Length > 0 && Dentro(p, Perfil))
            {
                string rel = p.Substring(Math.Min(p.Length, Perfil.Length)).TrimStart('\\');
                if (rel.StartsWith("ntuser.", StringComparison.OrdinalIgnoreCase)) return 2;
                if (rel.StartsWith(".")) return 1;
            }
            else if (Usuarios.Length > 0 && Dentro(p, Usuarios))
                return Dentro(p, Usuarios + "\\Public") ? 1 : 2; // perfiles ajenos
            foreach (string c in Precaucion) if (Dentro(p, c)) return 1;
            return 0;
        }
    }

    // Analisis en segundo plano: PowerShell consulta los contadores y puede cancelar.
    public class Analisis
    {
        public Carpeta Raiz; public long NArchivos, NCarpetas, Bytes, SinAcceso;
        public volatile bool Cancelar; public volatile bool Fin; public string Actual = ""; public string Falla = "";
        public Dictionary<string, string> Tipos;

        public void Iniciar(string ruta, Dictionary<string, string> tipos)
        {
            Tipos = tipos;
            Raiz = new Carpeta(); Raiz.Nombre = ruta;
            try { Nat.RtlSetProcessPlaceholderCompatibilityMode(2); } catch { }
            Thread t = new Thread(Correr, 16 * 1024 * 1024); t.IsBackground = true; t.Start();
        }
        void Correr()
        {
            try { Recorrer(Raiz, Raiz.Nombre); } catch (Exception e) { Falla = e.Message; }
            Fin = true;
        }
        void Recorrer(Carpeta c, string ruta)
        {
            if (Cancelar) return;
            Actual = ruta; NCarpetas++;
            c.Riesgo = Proteccion.Evaluar(ruta);
            bool ok;
            List<Nat.FindData> l = Nat.List(ruta, out ok);
            if (!ok) { c.Error = true; SinAcceso++; }
            foreach (Nat.FindData d in l)
            {
                if (Cancelar) return;
                if (d.IsLink) { c.ConEnlaces = true; continue; }
                if (d.IsDir)
                {
                    Carpeta h = new Carpeta(); h.Nombre = d.Name; h.Padre = c;
                    c.Hijas.Add(h);
                    Recorrer(h, Nat.Join(ruta, d.Name));
                    c.Total += h.Total; c.Cuenta += h.Cuenta;
                }
                else
                {
                    Archivo a = new Archivo(); a.Nombre = d.Name; a.Dir = c; a.Tam = d.Size; a.Escrito = d.Write; a.Nube = d.IsCloud;
                    a.Bytes = d.IsCloud ? 0 : d.Size;
                    if (!d.IsCloud && (d.Attr & 0xA00) != 0)
                    {
                        uint hi, lo = Nat.GetCompressedFileSizeW(Nat.Join(Nat.Long(ruta), d.Name), out hi);
                        if (lo != 0xFFFFFFFF || hi != 0) { long real = ((long)hi << 32) | lo; if (real < a.Bytes) a.Bytes = real; }
                    }
                    c.Archivos.Add(a); c.Total += a.Bytes; c.Cuenta++; NArchivos++; Bytes += a.Bytes;
                }
            }
        }
        IEnumerable<Carpeta> Todas()
        {
            Stack<Carpeta> p = new Stack<Carpeta>(); p.Push(Raiz);
            while (p.Count > 0) { Carpeta c = p.Pop(); yield return c; foreach (Carpeta h in c.Hijas) p.Push(h); }
        }
        public string Tipo(string nombre)
        {
            int i = nombre.LastIndexOf('.'); string v;
            return i >= 0 && Tipos.TryGetValue(nombre.Substring(i).ToLowerInvariant(), out v) ? v : "Otros";
        }
        // antes = 0 -> sin filtro de fecha; soloNormal excluye rutas delicadas.
        public List<Archivo> Buscar(int n, long minimo, string tipo, long antes, bool soloNormal)
        {
            List<Archivo> r = new List<Archivo>();
            foreach (Carpeta c in Todas())
            {
                if (soloNormal && c.Riesgo == 1) continue;
                foreach (Archivo a in c.Archivos)
                {
                    if (a.Bytes < minimo || a.Bytes == 0) continue;
                    if (antes > 0 && a.Escrito >= antes) continue;
                    if (!string.IsNullOrEmpty(tipo) && Tipo(a.Nombre) != tipo) continue;
                    if (soloNormal && a.Riesgo != 0) continue;
                    r.Add(a);
                }
            }
            r.Sort(delegate(Archivo x, Archivo y) { return y.Bytes.CompareTo(x.Bytes); });
            if (r.Count > n) r.RemoveRange(n, r.Count - n);
            return r;
        }
        public List<Grupo> PorTipo()
        {
            Dictionary<string, Grupo> d = new Dictionary<string, Grupo>();
            foreach (Carpeta c in Todas()) foreach (Archivo a in c.Archivos)
            {
                string t = Tipo(a.Nombre); Grupo g;
                if (!d.TryGetValue(t, out g)) { g = new Grupo(); g.Nombre = t; d[t] = g; }
                g.Bytes += a.Bytes; g.Cuenta++;
            }
            List<Grupo> r = new List<Grupo>(d.Values);
            r.Sort(delegate(Grupo x, Grupo y) { return y.Bytes.CompareTo(x.Bytes); });
            return r;
        }
        public List<Carpeta> CarpetasGrandes(int n)
        {
            List<Carpeta> r = new List<Carpeta>();
            foreach (Carpeta c in Todas()) if (c.Padre != null && c.Total > 0) r.Add(c);
            r.Sort(delegate(Carpeta x, Carpeta y) { return y.Total.CompareTo(x.Total); });
            if (r.Count > n) r.RemoveRange(n, r.Count - n);
            return r;
        }
        static bool Vacia(Carpeta c)
        {
            if (c.Cuenta != 0 || c.Error || c.ConEnlaces) return false;
            foreach (Carpeta h in c.Hijas) if (!Vacia(h)) return false;
            return true;
        }
        public List<Carpeta> Vacias(int n)
        {
            List<Carpeta> r = new List<Carpeta>(); BuscarVacias(Raiz, r, n); return r;
        }
        void BuscarVacias(Carpeta c, List<Carpeta> r, int n)
        {
            foreach (Carpeta h in c.Hijas)
            {
                if (r.Count >= n) return;
                if (h.Nombre.StartsWith(".") || h.Nombre.Equals("node_modules", StringComparison.OrdinalIgnoreCase)) continue;
                // Riesgo 2 puede ser solo un ancestro protegido: se entra, pero nunca se propone.
                if (h.Riesgo == 1) continue;
                if (h.Riesgo == 0 && Vacia(h)) r.Add(h); else BuscarVacias(h, r, n);
            }
        }
        public List<Archivo> Candidatos(long minimo)
        {
            Dictionary<long, List<Archivo>> d = new Dictionary<long, List<Archivo>>();
            foreach (Carpeta c in Todas())
            {
                if (c.Riesgo == 1) continue;
                foreach (Archivo a in c.Archivos)
                {
                    if (a.Nube || a.Tam < minimo || a.Tam == 0) continue;
                    if (a.Riesgo != 0) continue;
                    List<Archivo> l;
                    if (!d.TryGetValue(a.Tam, out l)) { l = new List<Archivo>(); d[a.Tam] = l; }
                    l.Add(a);
                }
            }
            List<Archivo> r = new List<Archivo>();
            foreach (List<Archivo> l in d.Values) if (l.Count > 1) r.AddRange(l);
            return r;
        }
        // Descuenta del arbol lo que ya no existe.
        public void Quitar(Archivo a)
        {
            if (!a.Dir.Archivos.Remove(a)) return;
            for (Carpeta c = a.Dir; c != null; c = c.Padre) { c.Total -= a.Bytes; c.Cuenta--; }
            Bytes -= a.Bytes; NArchivos--;
        }
        public void Quitar(Carpeta k)
        {
            if (k.Padre == null || !k.Padre.Hijas.Remove(k)) return;
            for (Carpeta c = k.Padre; c != null; c = c.Padre) { c.Total -= k.Total; c.Cuenta -= k.Cuenta; }
            Bytes -= k.Total; NArchivos -= k.Cuenta;
        }
    }

    public class Duplicados
    {
        public volatile bool Cancelar; public volatile bool Fin; public string Falla = "";
        public long Hechos, Total; public string Actual = "";
        public List<List<Archivo>> Grupos = new List<List<Archivo>>();
        List<Archivo> cand;

        public void Iniciar(List<Archivo> candidatos)
        {
            cand = candidatos; foreach (Archivo a in cand) Total += a.Tam;
            Thread t = new Thread(Correr); t.IsBackground = true; t.Start();
        }
        void Correr()
        {
            try
            {
                Dictionary<string, List<Archivo>> parcial = new Dictionary<string, List<Archivo>>();
                HashSet<string> ids = new HashSet<string>();
                foreach (Archivo a in cand)
                {
                    if (Cancelar) return;
                    Actual = a.Ruta; string id;
                    string h = Hash(a.Ruta, 65536, out id);
                    // Mismo id = enlace duro al mismo contenido: borrarlo no libera nada.
                    if (h == null || !ids.Add(id)) { Hechos += a.Tam; continue; }
                    Meter(parcial, a.Tam + "|" + h, a);
                }
                Dictionary<string, List<Archivo>> total = new Dictionary<string, List<Archivo>>();
                foreach (List<Archivo> l in parcial.Values)
                {
                    if (l.Count < 2) { Hechos += l[0].Tam; continue; }
                    foreach (Archivo a in l)
                    {
                        if (Cancelar) return;
                        Actual = a.Ruta; string id;
                        string h = Hash(a.Ruta, long.MaxValue, out id);
                        Hechos += a.Tam;
                        if (h != null) Meter(total, a.Tam + "|" + h, a);
                    }
                }
                foreach (List<Archivo> l in total.Values) if (l.Count > 1)
                {
                    l.Sort(delegate(Archivo x, Archivo y) { return x.Escrito.CompareTo(y.Escrito); });
                    Grupos.Add(l);
                }
                Grupos.Sort(delegate(List<Archivo> x, List<Archivo> y) { return (y[0].Tam * (y.Count - 1)).CompareTo(x[0].Tam * (x.Count - 1)); });
            }
            catch (Exception e) { Falla = e.Message; }
            finally { Fin = true; }
        }
        static void Meter(Dictionary<string, List<Archivo>> d, string k, Archivo a)
        {
            List<Archivo> l; if (!d.TryGetValue(k, out l)) { l = new List<Archivo>(); d[k] = l; } l.Add(a);
        }
        string Hash(string ruta, long limite, out string id)
        {
            id = "";
            try
            {
                using (SafeFileHandle h = Nat.CreateFileW(Nat.Long(ruta), 0x80000000, 5, IntPtr.Zero, 3, 0x08000000, IntPtr.Zero))
                {
                    if (h.IsInvalid) return null;
                    Nat.FileInfoH i;
                    if (!Nat.GetFileInformationByHandle(h, out i)) return null;
                    id = i.Vol + ":" + i.IdxHi + ":" + i.IdxLo;
                    using (FileStream fs = new FileStream(h, FileAccess.Read, 1))
                    using (SHA256 sha = SHA256.Create())
                    {
                        byte[] b = new byte[1 << 20]; long resta = limite;
                        while (resta > 0 && !Cancelar)
                        {
                            int n = fs.Read(b, 0, (int)Math.Min(b.Length, resta));
                            if (n <= 0) break;
                            sha.TransformBlock(b, 0, n, null, 0); resta -= n;
                        }
                        if (Cancelar) return null;
                        sha.TransformFinalBlock(b, 0, 0);
                        return Convert.ToBase64String(sha.Hash);
                    }
                }
            }
            catch { return null; }
        }
        // Identidad de contenido justo antes de borrar.
        public static string HuellaCompleta(string ruta) { string id; return new Duplicados().Hash(ruta, long.MaxValue, out id); }
    }

    public class Limpieza { public long Bytes; public long Cuenta; public long Fallos; }

    public static class Ops
    {
        public static bool Existe(string p) { return Nat.GetFileAttributesW(Nat.Long(p)) != 0xFFFFFFFF; }

        // Ruta real tras resolver uniones, subst y nombres 8.3; null si no se puede abrir.
        public static string RutaReal(string p)
        {
            using (SafeFileHandle h = Nat.CreateFileW(Nat.Long(p), 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero))
            {
                if (h.IsInvalid) return null;
                System.Text.StringBuilder b = new System.Text.StringBuilder(33000);
                uint n = Nat.GetFinalPathNameByHandleW(h, b, (uint)b.Capacity, 0);
                if (n == 0 || n >= b.Capacity) return null;
                string s = b.ToString();
                if (s.StartsWith(@"\\?\UNC\")) return @"\\" + s.Substring(8);
                return s.StartsWith(@"\\?\") ? s.Substring(4) : s;
            }
        }

        // Mide (simular) o borra definitivamente el CONTENIDO de una carpeta basura. No sigue enlaces.
        public static Limpieza Limpiar(string raiz, string patron, bool recursivo, double diasMin, bool simular)
        {
            Limpieza l = new Limpieza();
            long corte = diasMin > 0 ? DateTime.Now.AddDays(-diasMin).ToFileTime() : long.MaxValue;
            Regex rx = string.IsNullOrEmpty(patron) ? null : new Regex(patron, RegexOptions.IgnoreCase);
            Vaciar(raiz, rx, recursivo, corte, simular, l);
            return l;
        }
        static void Vaciar(string dir, Regex rx, bool rec, long corte, bool sim, Limpieza l)
        {
            bool ok;
            foreach (Nat.FindData d in Nat.List(dir, out ok))
            {
                if (d.IsReparse) continue;
                string p = Nat.Join(dir, d.Name);
                if (d.IsDir)
                {
                    if (!rec) continue;
                    Vaciar(p, rx, true, corte, sim, l);
                    if (!sim && rx == null && d.Create < corte) Nat.RemoveDirectoryW(Nat.Long(p)); // solo si quedo vacia
                    continue;
                }
                if (rx != null && !rx.IsMatch(d.Name)) continue;
                if (Math.Max(d.Write, d.Create) >= corte) continue;
                if (!sim)
                {
                    string lp = Nat.Long(p);
                    if ((d.Attr & 1) != 0) Nat.SetFileAttributesW(lp, 0x80);
                    if (!Nat.DeleteFileW(lp)) { l.Fallos++; continue; }
                }
                l.Bytes += d.Size; l.Cuenta++;
            }
        }

        // 0 = enviado; otro = codigo de error; -1 = cancelado.
        public static int APapelera(string ruta)
        {
            Nat.ShOp op = new Nat.ShOp();
            op.hwnd = Nat.GetConsoleWindow(); op.func = 3; op.from = ruta + "\0";
            // ALLOWUNDO | NOCONFIRMATION | SILENT | NOERRORUI | WANTNUKEWARNING:
            // si no cabe en la Papelera, Windows pregunta en vez de destruirlo.
            op.flags = 0x40 | 0x10 | 0x4 | 0x400 | 0x4000;
            int r = Nat.SHFileOperationW(ref op);
            return r != 0 ? r : (op.aborted != 0 ? -1 : 0);
        }
        public static bool BorrarDefinitivo(string ruta)
        {
            uint a = Nat.GetFileAttributesW(Nat.Long(ruta));
            if (a == 0xFFFFFFFF) return false;
            if ((a & 0x400) != 0) return false; // nunca a traves de enlaces o marcadores de nube
            if ((a & 0x10) == 0)
            {
                if ((a & 1) != 0) Nat.SetFileAttributesW(Nat.Long(ruta), 0x80);
                return Nat.DeleteFileW(Nat.Long(ruta));
            }
            bool ok;
            foreach (Nat.FindData d in Nat.List(ruta, out ok)) BorrarDefinitivo(Nat.Join(ruta, d.Name));
            return Nat.RemoveDirectoryW(Nat.Long(ruta));
        }
        // Solo tiene exito si de verdad no hay archivos dentro.
        public static bool BorrarVacia(string ruta)
        {
            uint a = Nat.GetFileAttributesW(Nat.Long(ruta));
            if (a == 0xFFFFFFFF || (a & 0x10) == 0 || (a & 0x400) != 0) return false;
            if (!SinArchivos(ruta)) return false;
            return QuitarVacia(ruta);
        }
        static bool SinArchivos(string ruta)
        {
            bool ok;
            foreach (Nat.FindData d in Nat.List(ruta, out ok))
            {
                if (!d.IsDir || d.IsReparse) return false;
                if (!SinArchivos(Nat.Join(ruta, d.Name))) return false;
            }
            return ok;
        }
        static bool QuitarVacia(string ruta)
        {
            bool ok;
            foreach (Nat.FindData d in Nat.List(ruta, out ok)) if (d.IsDir && !d.IsReparse) QuitarVacia(Nat.Join(ruta, d.Name));
            return Nat.RemoveDirectoryW(Nat.Long(ruta));
        }
        public static long[] Papelera(string raiz)
        {
            Nat.BinInfo i = new Nat.BinInfo(); i.cb = Marshal.SizeOf(typeof(Nat.BinInfo));
            return Nat.SHQueryRecycleBinW(raiz, ref i) == 0 ? new long[] { i.size, i.count } : new long[] { 0, 0 };
        }
        public static int VaciarPapelera(string raiz) { return Nat.SHEmptyRecycleBinW(IntPtr.Zero, raiz, 7); }
    }
}
'@

if (-not ('AuditorDisco.Analisis' -as [type])) { Add-Type -TypeDefinition $script:CodigoMotor -ErrorAction Stop }

# ------------------------------------------------------------------ Estado y configuración
$script:Admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
$script:Analisis = $null
$script:FechaAnalisis = $null
$script:Objetivo = $null
$script:Perfil = [Environment]::GetFolderPath('UserProfile')
$script:Local = [Environment]::GetFolderPath('LocalApplicationData')
$script:Roaming = [Environment]::GetFolderPath('ApplicationData')
$script:Win = [Environment]::GetFolderPath('Windows')
$script:DirHerramienta = if ($env:AUDITOR_DISCO_DIR) { $env:AUDITOR_DISCO_DIR } else { $PSScriptRoot }
$script:DirReportes = Join-Path $script:DirHerramienta 'Reportes'
$script:Liberado = [long]0

$script:Tipos = New-Object 'System.Collections.Generic.Dictionary[string,string]'
$mapa = @{
    'Vídeo'          = '.mp4 .mkv .avi .mov .wmv .flv .webm .m4v .mpg .mpeg .ts .vob'
    'Imágenes'       = '.jpg .jpeg .png .gif .bmp .tif .tiff .webp .heic .raw .cr2 .nef .arw .psd .svg'
    'Música y audio' = '.mp3 .wav .flac .aac .ogg .m4a .wma .opus'
    'Documentos'     = '.pdf .doc .docx .xls .xlsx .ppt .pptx .txt .odt .ods .odp .csv .epub .rtf .md'
    'Comprimidos'    = '.zip .rar .7z .tar .gz .bz2 .xz .tgz .zst'
    'Instaladores'   = '.msi .msix .msixbundle .appx .appxbundle .msu .msp'
    'Ejecutables'    = '.exe .dll .sys .ocx'
    'Discos e ISO'   = '.iso .img .vhd .vhdx .vmdk .vdi .qcow2 .wim .esd'
    'Copias'         = '.bak .old .backup .dmp .tmp'
    'Registros'      = '.log .etl .evtx'
    'Bases de datos' = '.db .sqlite .mdf .ldf .pst .ost .accdb'
    'Juegos (datos)' = '.pak .ucas .utoc .bundle .vpk .assets .rpf .wad'
    'Modelos IA'     = '.gguf .safetensors .ckpt .onnx .pt .pth'
    'Código'         = '.js .py .cs .java .cpp .c .h .html .css .json .xml .ps1 .php .go .rs'
}
foreach ($k in $mapa.Keys) { foreach ($e in $mapa[$k].Split(' ')) { $script:Tipos[$e] = $k } }

function Get-CarpetaConocida([string]$Nombre, [string]$Defecto) {
    try {
        $v = (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders' -ErrorAction Stop).$Nombre
        if ($v) { return [Environment]::ExpandEnvironmentVariables($v) }
    } catch { }
    Join-Path $script:Perfil $Defecto
}
$script:Descargas = Get-CarpetaConocida '{374DE290-123F-4565-9164-39C4925E467B}' 'Downloads'
$script:Nubes = @(@($env:OneDrive, $env:OneDriveConsumer, $env:OneDriveCommercial) | Where-Object { $_ } | Select-Object -Unique)

function Initialize-Proteccion {
    $p = [AuditorDisco.Proteccion]
    $p::Bloqueados.Clear(); $p::Precaucion.Clear(); $p::Exactos.Clear()
    foreach ($r in @($script:Win, $env:ProgramFiles, ${env:ProgramFiles(x86)}, $env:ProgramW6432, $env:ProgramData, $script:DirHerramienta)) {
        if ($r) { $p::Bloqueados.Add($r.TrimEnd('\')) }
    }
    $p::Usuarios = Split-Path $script:Perfil
    $p::Perfil = $script:Perfil
    foreach ($r in @((Join-Path $script:Perfil 'AppData'), $script:Local, $script:Roaming)) { $p::Precaucion.Add($r); $p::Exactos.Add($r) }
    foreach ($r in @($script:Perfil, $script:Descargas) + $script:Nubes) { $p::Exactos.Add($r) }
    foreach ($n in 'Desktop', 'MyDocuments', 'MyPictures', 'MyMusic', 'MyVideos', 'Favorites', 'StartMenu') {
        $r = [Environment]::GetFolderPath($n); if ($r) { $p::Exactos.Add($r) }
    }
    foreach ($n in 'Desktop', 'Documents', 'Pictures', 'Music', 'Videos', 'Downloads', 'Contacts', 'Links', 'Searches', 'Saved Games') {
        $p::Exactos.Add((Join-Path $script:Perfil $n))
    }
}
Initialize-Proteccion

# ------------------------------------------------------------------ Utilidades
function Format-Tam([double]$B) {
    if ($B -ge 1TB) { return '{0:N2} TB' -f ($B / 1TB) }
    if ($B -ge 1GB) { return '{0:N2} GB' -f ($B / 1GB) }
    if ($B -ge 1MB) { return '{0:N1} MB' -f ($B / 1MB) }
    if ($B -ge 1KB) { return '{0:N0} KB' -f ($B / 1KB) }
    '{0:N0} B' -f $B
}
function Format-Corto([string]$T, [int]$N) {
    if ($N -lt 4) { return '' }
    if ($T.Length -le $N) { return $T }
    $izq = [int][Math]::Floor(($N - 1) * 0.4); $der = $N - 1 - $izq
    $T.Substring(0, $izq) + '…' + $T.Substring($T.Length - $der)
}
function Get-Barra([double]$Frac, [int]$N) {
    $k = [int][Math]::Round([Math]::Max([double]0, [Math]::Min([double]1, $Frac)) * $N)
    ('█' * $k) + ('░' * ($N - $k))
}
function Get-Suma([object[]]$L) { $s = [long]0; foreach ($x in $L) { if ($x) { $s += $x.Bytes } }; $s }
function Read-Tecla { [Console]::ReadKey($true) }
function Test-Tecla { [Console]::KeyAvailable }
function Read-Texto([string]$Mensaje) {
    [Console]::CursorVisible = $true
    Write-Host "  $Mensaje " -NoNewline -ForegroundColor Yellow
    $r = Read-Host
    [Console]::CursorVisible = $false
    $r
}
function Wait-Tecla([string]$M = 'Pulsa una tecla para continuar...') {
    Write-Host ''; Write-Host "  $M" -ForegroundColor DarkGray
    [void](Read-Tecla)
}
function Read-SiNo([string]$Pregunta) {
    Write-Host ''
    Write-Host "  $Pregunta [S/N] " -NoNewline -ForegroundColor Yellow
    while ($true) {
        $k = Read-Tecla
        if ($k.Key -eq 'S') { Write-Host 'Sí'; return $true }
        if ($k.Key -eq 'N' -or $k.Key -eq 'Escape') { Write-Host 'No'; return $false }
    }
}
function Read-Palabra([string]$Pregunta) {
    Write-Host ''
    (Read-Texto "$Pregunta Escribe ELIMINAR para continuar (o Enter para cancelar):").Trim() -ceq 'ELIMINAR'
}
function Show-Titulo([string]$T, [string]$Sub = '') {
    Clear-Host
    Write-Host ''
    Write-Host "  $T" -ForegroundColor Cyan
    if ($Sub) { Write-Host "  $Sub" -ForegroundColor DarkGray }
    Write-Host ''
}
function Write-Fila([int]$Y, [string]$T, $Color = 'Gray', $Fondo = 'Black') {
    $w = [Console]::WindowWidth - 1
    if ($T.Length -gt $w) { $T = $T.Substring(0, $w) }
    [Console]::SetCursorPosition(0, $Y)
    Write-Host $T.PadRight($w) -NoNewline -ForegroundColor $Color -BackgroundColor $Fondo
}
function Get-DirReportes {
    try {
        if (-not (Test-Path -LiteralPath $script:DirReportes)) { [void](New-Item -ItemType Directory $script:DirReportes -ErrorAction Stop) }
    } catch {
        $script:DirReportes = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'AuditorDisco'
        [void](New-Item -ItemType Directory $script:DirReportes -Force)
    }
    $script:DirReportes
}
function Write-Historial([string]$Accion, [string]$RutaX, [long]$Bytes, [string]$Resultado) {
    try {
        [pscustomobject]@{ Fecha = (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'); Accion = $Accion; Ruta = $RutaX; Bytes = $Bytes; Resultado = $Resultado } |
            Export-Csv -LiteralPath (Join-Path (Get-DirReportes) 'historial.csv') -Append -NoTypeInformation -Encoding UTF8
    } catch { Write-Host "  No se pudo escribir el historial: $($_.Exception.Message)" -ForegroundColor DarkYellow }
}
function Test-Nube([string]$R) { foreach ($n in $script:Nubes) { if ([AuditorDisco.Proteccion]::Dentro($R, $n)) { return $true } }; $false }

function New-Elem {
    # Riesgo: 0 normal, 1 precaución, 2 protegido. Auto: si la tecla A puede marcarlo.
    param($Nombre, [long]$Bytes, [string]$Info = '', [string]$RutaX = '', [int]$Riesgo = 0, [bool]$Auto = $true, $Dato = $null, [bool]$Dir = $false, [int]$Grupo = 0, [string]$Aviso = '')
    [pscustomobject]@{ Nombre = $Nombre; Bytes = $Bytes; Info = $Info; Ruta = $RutaX; Riesgo = $Riesgo; Auto = $Auto; Dato = $Dato; Dir = $Dir; Marcado = $false; Grupo = $Grupo; Aviso = $Aviso; Fecha = $null }
}
function ConvertTo-ElemArchivo($Arch) {
    $rt = $Arch.Ruta
    New-Elem -Nombre $rt -Bytes $Arch.Bytes -Info $Arch.Fecha.ToString('yyyy-MM-dd') -RutaX $rt -Riesgo $Arch.Riesgo -Dato $Arch -Aviso $(if ($rt.Contains(':\$Recycle.Bin\')) { 'Ya está en la Papelera: vacíala desde Archivos basura.' } else { '' })
}

# ------------------------------------------------------------------ Lista interactiva
function Show-Lista {
    <# Devuelve @{Accion; Indice}. Las marcas quedan en la propiedad Marcado de cada elemento. #>
    param([string]$Titulo, [string]$Sub, [object[]]$Items, [switch]$Menu, [switch]$Explorador, [switch]$SoloVer, [int]$Indice = 0)
    $Items = @($Items | Where-Object { $_ }); $n = $Items.Count
    if ($n -eq 0) { Show-Titulo $Titulo $Sub; Write-Host '  No se encontró nada aquí.' -ForegroundColor Green; Wait-Tecla; return @{ Accion = 'Esc'; Indice = 0 } }
    $cur = [Math]::Max(0, [Math]::Min($Indice, $n - 1)); $top = 0; $aviso = ''; $medida = ''
    $selec = -not $Menu -and -not $SoloVer
    while ($true) {
        $ancho = [Console]::WindowWidth; $alto = [Console]::WindowHeight
        if ("$ancho x $alto" -ne $medida) { Clear-Host; [Console]::CursorVisible = $false; $medida = "$ancho x $alto" }
        $vis = [Math]::Max(3, $alto - 9)
        if ($cur -lt $top) { $top = $cur }
        if ($cur -ge $top + $vis) { $top = $cur - $vis + 1 }
        Write-Fila 0 ''
        Write-Fila 1 "  $Titulo" 'Cyan'
        Write-Fila 2 "  $Sub" 'DarkGray'
        Write-Fila 3 ''
        for ($i = 0; $i -lt $vis; $i++) {
            $j = $top + $i; $y = 4 + $i
            if ($j -ge $n) { Write-Fila $y ''; continue }
            $it = $Items[$j]
            $marca = if (-not $selec) { '' } elseif ($it.Riesgo -eq 2) { '[-] ' } elseif ($it.Marcado) { '[x] ' } else { '[ ] ' }
            $cola = if ($it.Info) { '  ' + $it.Info } else { '' }
            $tamT = if ($it.Bytes -ge 0) { '{0,10}  ' -f (Format-Tam $it.Bytes) } else { '' }
            $gr = if ($it.Grupo) { '#{0,-4}' -f $it.Grupo } else { '' }
            $pre = $(if ($j -eq $cur) { ' > ' } else { '   ' }) + $marca + $tamT + $gr
            $esp = $ancho - 1 - $pre.Length - $cola.Length
            $fila = $pre + (Format-Corto $it.Nombre $esp).PadRight([Math]::Max(0, $esp)) + $cola
            $color = if ($it.Riesgo -eq 2) { 'DarkGray' } elseif ($it.Marcado) { 'Green' } elseif ($it.Riesgo -eq 1) { 'Yellow' } elseif ($it.Dir) { 'White' } else { 'Gray' }
            if ($j -eq $cur) { Write-Fila $y $fila 'White' 'DarkBlue' } else { Write-Fila $y $fila $color }
        }
        $it = $Items[$cur]; $y = 4 + $vis
        Write-Fila $y ''
        $detalle = if ($aviso) { $aviso } else { $it.Ruta }
        Write-Fila ($y + 1) ('  ' + (Format-Corto $detalle ($ancho - 4))) $(if ($aviso) { 'Yellow' } else { 'DarkCyan' })
        if ($Menu) { Write-Fila ($y + 2) '  ↑↓ mover   Enter elegir   Esc volver' 'DarkGray' }
        elseif ($SoloVer) { Write-Fila ($y + 2) ("  {0}/{1}   ↑↓ mover   O abrir ubicación   Esc volver" -f ($cur + 1), $n) 'DarkGray' }
        else {
            $mk = @($Items | Where-Object { $_.Marcado })
            Write-Fila ($y + 2) ("  {0}/{1}   Marcados: {2} ({3})" -f ($cur + 1), $n, $mk.Count, (Format-Tam (Get-Suma $mk))) $(if ($mk.Count) { 'Green' } else { 'DarkGray' })
            $ayuda = if ($Explorador) { '  Espacio marcar  Enter entrar  ← subir  A todo  N nada  E eliminar  O abrir  Esc volver' }
            else { '  Espacio marcar   A todo   N nada   Enter/E eliminar marcados   O abrir ubicación   Esc volver' }
            Write-Fila ($y + 3) $ayuda 'DarkGray'
        }
        $aviso = ''
        $tecla = (Read-Tecla).Key.ToString()
        if ($tecla -eq 'Delete' -or ($tecla -eq 'Enter' -and $selec -and -not $Explorador)) { $tecla = 'E' }
        if ($tecla -eq 'Backspace') { $tecla = 'LeftArrow' }
        if ($tecla -eq 'Spacebar' -and $Menu) { $tecla = 'Enter' }
        switch ($tecla) {
            'UpArrow' { $cur = if ($cur -gt 0) { $cur - 1 } else { $n - 1 } }
            'DownArrow' { $cur = if ($cur -lt $n - 1) { $cur + 1 } else { 0 } }
            'PageUp' { $cur = [Math]::Max(0, $cur - $vis) }
            'PageDown' { $cur = [Math]::Min($n - 1, $cur + $vis) }
            'Home' { $cur = 0 }
            'End' { $cur = $n - 1 }
            'Escape' { return @{ Accion = 'Esc'; Indice = $cur } }
            'Enter' { if ($Menu -or $Explorador) { return @{ Accion = 'Enter'; Indice = $cur } } }
            'LeftArrow' { if ($Explorador) { return @{ Accion = 'Subir'; Indice = $cur } } }
            'O' { if ($it.Ruta) { Start-Process explorer.exe "/select,`"$($it.Ruta)`"" } }
            'Spacebar' {
                if ($selec) {
                    if ($it.Riesgo -eq 2) { $aviso = if ($it.Aviso) { $it.Aviso } else { 'Protegido: es parte del sistema o una carpeta esencial, no se puede eliminar.' } }
                    else {
                        $it.Marcado = -not $it.Marcado
                        if ($it.Marcado -and $it.Riesgo -eq 1) { $aviso = if ($it.Aviso) { $it.Aviso } else { 'Precaución: son datos de programas; podrías perder ajustes o sesiones.' } }
                        if ($cur -lt $n - 1) { $cur++ }
                    }
                }
            }
            'A' {
                if ($selec) {
                    foreach ($x in $Items) { if ($x.Riesgo -eq 0 -and $x.Auto) { $x.Marcado = $true } }
                    $aviso = 'Marcado todo lo seguro (lo amarillo y lo protegido queda fuera).'
                }
            }
            'N' { if ($selec) { foreach ($x in $Items) { $x.Marcado = $false } } }
            'E' {
                if ($selec) {
                    if (@($Items | Where-Object { $_.Marcado }).Count) { return @{ Accion = 'Eliminar'; Indice = $cur } }
                    $aviso = 'Primero marca algo con la barra espaciadora.'
                }
            }
        }
    }
}
function Show-Menu([string]$Titulo, [string]$Sub, [string[]]$Opciones, [int]$Indice = 0) {
    $its = @(foreach ($o in $Opciones) { New-Elem -Nombre $o -Bytes -1 })
    $r = Show-Lista -Titulo $Titulo -Sub $Sub -Items $its -Menu -Indice $Indice
    if ($r.Accion -eq 'Esc') { -1 } else { $r.Indice }
}

# ------------------------------------------------------------------ Análisis
function Start-Analisis([string]$R, [string]$Titulo = 'Analizando') {
    $an = New-Object AuditorDisco.Analisis
    Show-Titulo "$Titulo $R" 'Solo lectura. Pulsa Esc para cancelar.'
    $y = [Console]::CursorTop
    $an.Iniciar($R, $script:Tipos)
    $giro = '|/-\'; $i = 0
    while (-not $an.Fin) {
        Write-Fila $y ("  {0}  {1:N0} archivos   {2:N0} carpetas   {3}" -f $giro[$i++ % 4], $an.NArchivos, $an.NCarpetas, (Format-Tam $an.Bytes)) 'White'
        Write-Fila ($y + 1) ('  ' + (Format-Corto $an.Actual ([Console]::WindowWidth - 4))) 'DarkGray'
        Start-Sleep -Milliseconds 120
        if ((Test-Tecla) -and (Read-Tecla).Key -eq 'Escape') { $an.Cancelar = $true }
    }
    if ($an.Cancelar) { return $null }
    if ($an.Falla) { Write-Host ''; Write-Host "  Error en el análisis: $($an.Falla)" -ForegroundColor Red; Wait-Tecla; return $null }
    $an
}
function Resolve-Objetivo([string]$T) {
    if ($T -match '^[A-Za-z]:$') { $T += '\' }
    if (Test-Path -LiteralPath $T -PathType Container) {
        $real = [AuditorDisco.Ops]::RutaReal((Resolve-Path -LiteralPath $T).ProviderPath)
        if ($real) { return $real }
    }
    Write-Host "  La carpeta no existe o no se puede abrir: $T" -ForegroundColor Red
    Wait-Tecla
    $null
}
function Select-Objetivo {
    $d = @([IO.DriveInfo]::GetDrives() | Where-Object { $_.IsReady -and $_.DriveType -in 'Fixed', 'Removable' })
    $op = @(foreach ($x in $d) { '{0}  {1,-18} {2}  {3} libres de {4}' -f $x.Name, (Format-Corto $x.VolumeLabel 18), (Get-Barra (($x.TotalSize - $x.TotalFreeSpace) / $x.TotalSize) 20), (Format-Tam $x.TotalFreeSpace), (Format-Tam $x.TotalSize) })
    $op += "Mi carpeta de usuario  ($script:Perfil)"
    $op += 'Otra carpeta (escribir la ruta)'
    $i = Show-Menu '¿Qué quieres analizar?' 'Elige un disco o una carpeta' $op
    if ($i -lt 0) { return $null }
    if ($i -lt $d.Count) { return $d[$i].Name }
    if ($i -eq $d.Count) { return $script:Perfil }
    Show-Titulo 'Otra carpeta'
    $t = (Read-Texto 'Ruta completa:').Trim().Trim('"')
    if (-not $t) { return $null }
    Resolve-Objetivo $t
}
function Confirm-Analisis {
    <# Garantiza que haya un análisis en memoria. #>
    if ($script:Analisis) { return $true }
    if (-not $script:Objetivo) { $script:Objetivo = Select-Objetivo; if (-not $script:Objetivo) { return $false } }
    $script:Analisis = Start-Analisis $script:Objetivo
    $script:FechaAnalisis = Get-Date
    [bool]$script:Analisis
}

# ------------------------------------------------------------------ Eliminación
$script:CapPapelera = @{}
function Get-CapPapelera([string]$Unidad) {
    <# Bytes máximos de la Papelera de esa unidad; -1 si no se sabe; 0 si no hay Papelera. #>
    if ($script:CapPapelera.ContainsKey($Unidad)) { return $script:CapPapelera[$Unidad] }
    $cap = [long]-1
    try {
        if ((New-Object IO.DriveInfo $Unidad).DriveType -ne 'Fixed') { $cap = 0 }
        else {
            $v = Get-CimInstance Win32_Volume -Filter "DriveLetter='$($Unidad.Substring(0,2))'" -ErrorAction Stop
            if ($v.DeviceID -match '\{[^}]+\}') {
                $q = Get-ItemProperty "HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\$($Matches[0])" -ErrorAction Stop
                if ($q.NukeOnDelete -eq 1) { $cap = 0 } elseif ($q.MaxCapacity) { $cap = [long]$q.MaxCapacity * 1MB }
            }
        }
    } catch { }
    $script:CapPapelera[$Unidad] = $cap
    $cap
}
function Test-Papelera($It) {
    $r = $It.Ruta
    if ($r.StartsWith('\\') -or $r.Length -ge 248) { return $false }
    if ($r -match '[ .](\\|$)') { return $false }
    $cap = Get-CapPapelera ($r.Substring(0, 3))
    if ($cap -eq 0) { return $false }
    if ($cap -gt 0 -and $It.Bytes -gt $cap) { return $false }
    $true
}
function Get-RiesgoReal([string]$R) {
    $real = [AuditorDisco.Ops]::RutaReal($R)
    $n = [AuditorDisco.Proteccion]::Evaluar($R)
    if ($real -and $real -ne $R) { $n = [Math]::Max($n, [AuditorDisco.Proteccion]::Evaluar($real)) }
    $n
}
function Remove-Anidados([object[]]$L) {
    <# Si se marcó una carpeta y algo dentro de ella, basta con la carpeta. #>
    $dirs = @($L | Where-Object { $_.Dir })
    foreach ($x in $L) {
        $dentro = $false
        foreach ($d in $dirs) { if ($d.Ruta -ne $x.Ruta -and [AuditorDisco.Proteccion]::Dentro($x.Ruta, $d.Ruta)) { $dentro = $true; break } }
        if (-not $dentro) { $x }
    }
}
function Show-Resumen([object[]]$L, [string]$Destino, $Color) {
    Write-Host ("  {0} elemento(s), {1}  →  {2}" -f $L.Count, (Format-Tam (Get-Suma $L)), $Destino) -ForegroundColor $Color
    Write-Host ''
    $max = [Math]::Max(5, [Console]::WindowHeight - 14)
    foreach ($x in @($L | Sort-Object Bytes -Descending | Select-Object -First $max)) {
        $ic = if ($x.Dir) { '[carpeta] ' } else { '' }
        Write-Host ('  {0,10}  {1}' -f (Format-Tam $x.Bytes), (Format-Corto ($ic + $x.Ruta) ([Console]::WindowWidth - 16))) -ForegroundColor $(if ($x.Riesgo -eq 1) { 'Yellow' } else { 'Gray' })
    }
    if ($L.Count -gt $max) { Write-Host "              ... y $($L.Count - $max) más" -ForegroundColor DarkGray }
}
function Invoke-Eliminar {
    <# Pregunta y elimina archivos personales (Papelera). Devuelve los elementos eliminados. #>
    param([object[]]$Items, [switch]$Vacias, $Analisis)
    $ok = @(); $no = @()
    foreach ($x in @(Remove-Anidados @($Items | Where-Object { $_.Marcado }))) {
        if (-not $x) { continue }
        $x.Riesgo = Get-RiesgoReal $x.Ruta
        if ($x.Riesgo -eq 2) { $x.Marcado = $false; $no += $x } else { $ok += $x }
    }
    Show-Titulo 'Confirmar eliminación'
    if ($no.Count) { Write-Host "  $($no.Count) elemento(s) protegido(s) se omiten." -ForegroundColor DarkYellow }
    if (-not $ok.Count) { Write-Host '  No queda nada que eliminar.'; Wait-Tecla; return }
    if ($Vacias) { $bin = @(); $def = $ok }
    else {
        $bin = @($ok | Where-Object { Test-Papelera $_ }); $def = @($ok | Where-Object { -not (Test-Papelera $_) })
    }
    if ($bin.Count) {
        Show-Resumen $bin 'PAPELERA (recuperable)' 'Cyan'
        $nube = @($bin | Where-Object { Test-Nube $_.Ruta }).Count
        if ($nube) { Write-Host ''; Write-Host "  Atención: $nube están en OneDrive; también se borrarán de la nube y de tus otros equipos." -ForegroundColor Yellow }
        if (@($bin | Where-Object { $_.Riesgo -eq 1 }).Count) {
            Write-Host ''; Write-Host '  Atención: lo amarillo son datos de programas; podrías perder ajustes, sesiones o partidas.' -ForegroundColor Yellow
            $si = Read-Palabra '¿Seguro?'
        } else { $si = Read-SiNo '¿Estás dispuesto a enviar esto a la Papelera?' }
        if (-not $si) { $bin = @(); Write-Host '  Cancelado, no se tocó nada.' -ForegroundColor DarkGray }
    }
    if ($def.Count) {
        Write-Host ''
        if ($Vacias) {
            Show-Resumen $def 'se quitan (carpetas sin ningún archivo)' 'Cyan'
            if (-not (Read-SiNo '¿Estás dispuesto a eliminar estas carpetas vacías?')) { $def = @() }
        } else {
            Show-Resumen $def 'DEFINITIVO: no caben en la Papelera o la unidad no tiene' 'Red'
            if (@($def | Where-Object { Test-Nube $_.Ruta }).Count) { Write-Host '  Atención: hay elementos de OneDrive; también se borrarán de la nube.' -ForegroundColor Yellow }
            if (-not (Read-Palabra 'Esto NO se podrá recuperar.')) { $def = @(); Write-Host '  Cancelado, no se borró nada definitivamente.' -ForegroundColor DarkGray }
        }
    }
    if (-not ($bin.Count + $def.Count)) { Wait-Tecla; return }
    Write-Host ''
    $hechos = @(); $sb = [long]0; $sd = [long]0; $fallos = @()
    foreach ($x in @($bin) + @($def)) {
        $esBin = $bin -contains $x
        $motivo = ''
        if (-not [AuditorDisco.Ops]::Existe($x.Ruta)) { $motivo = 'ya no existe' }
        elseif (-not $x.Dir -and $x.Dato) {
            # Si cambió desde el análisis, no es lo que el usuario vio: se deja.
            try {
                $f = New-Object IO.FileInfo $x.Ruta
                if ($f.Exists -and ($f.Length -ne $x.Dato.Tam -or $f.LastWriteTimeUtc.ToFileTimeUtc() -ne $x.Dato.Escrito)) { $motivo = 'cambió desde el análisis' }
            } catch { }
        }
        if (-not $motivo) {
            if ($Vacias) { if (-not [AuditorDisco.Ops]::BorrarVacia($x.Ruta)) { $motivo = 'ya no está vacía o sin permiso' } }
            elseif ($esBin) {
                $cod = [AuditorDisco.Ops]::APapelera($x.Ruta)
                if ($cod -eq -1) { $motivo = 'cancelado' } elseif ($cod -ne 0) { $motivo = "en uso o sin permiso (código $cod)" }
            }
            elseif (-not [AuditorDisco.Ops]::BorrarDefinitivo($x.Ruta)) { $motivo = 'en uso o sin permiso' }
            if (-not $motivo -and [AuditorDisco.Ops]::Existe($x.Ruta)) { $motivo = 'no se pudo eliminar' }
        }
        $acc = if ($Vacias) { 'Carpeta vacía' } elseif ($esBin) { 'Papelera' } else { 'Definitivo' }
        if ($motivo) { $fallos += "$($x.Ruta)  ($motivo)"; Write-Historial $acc $x.Ruta $x.Bytes "FALLO: $motivo"; continue }
        Write-Historial $acc $x.Ruta $x.Bytes 'OK'
        if ($esBin) { $sb += $x.Bytes } else { $sd += $x.Bytes }
        $hechos += $x
        if ($x.Dato -and $Analisis) { $Analisis.Quitar($x.Dato) }
    }
    # El análisis principal no conoce lo borrado desde otro análisis (Descargas): se repetirá.
    if ($hechos.Count -and $Analisis -ne $script:Analisis) { $script:Analisis = $null }
    $script:Liberado += $sd
    Write-Host "  Eliminados: $($hechos.Count)" -ForegroundColor Green
    if ($sb) { Write-Host "  $(Format-Tam $sb) en la Papelera: el espacio se libera al vaciarla (Archivos basura > PAPELERA)." -ForegroundColor Cyan }
    if ($sd) { Write-Host "  $(Format-Tam $sd) liberados." -ForegroundColor Green }
    foreach ($f in @($fallos | Select-Object -First 10)) { Write-Host "  No eliminado: $f" -ForegroundColor DarkYellow }
    if ($fallos.Count -gt 10) { Write-Host "  ... y $($fallos.Count - 10) más (ver historial)" -ForegroundColor DarkYellow }
    Wait-Tecla
    $hechos
}
function Show-YEliminar {
    <# Lista con marcas que se repite hasta salir. #>
    param([string]$Titulo, [string]$Sub, [object[]]$Items, [switch]$Vacias, [scriptblock]$AntesDeBorrar, $Analisis = $script:Analisis)
    $lista = @($Items); $idx = 0
    while ($true) {
        $r = Show-Lista -Titulo $Titulo -Sub $Sub -Items $lista -Indice $idx
        if ($r.Accion -ne 'Eliminar') { return }
        $idx = $r.Indice
        if ($AntesDeBorrar) { & $AntesDeBorrar $lista }
        $h = @(Invoke-Eliminar -Items $lista -Vacias:$Vacias -Analisis $Analisis)
        if ($h.Count) {
            $lista = @($lista | Where-Object { [AuditorDisco.Ops]::Existe($_.Ruta) })
            if (-not $lista.Count) { return }
        }
    }
}

# ------------------------------------------------------------------ Pantallas: espacio
function Show-Explorador {
    if (-not (Confirm-Analisis)) { return }
    $c = $script:Analisis.Raiz; $pos = @{}
    while ($true) {
        $its = @(
            foreach ($h in $c.Hijas) {
                $f = if ($c.Total) { $h.Total / $c.Total } else { 0 }
                New-Elem -Nombre ($h.Nombre + '\') -Bytes $h.Total -Info ('{0} {1,5:P0} {2,10:N0} arch.' -f (Get-Barra $f 10), $f, $h.Cuenta) -RutaX $h.Ruta -Riesgo $h.Riesgo -Dato $h -Dir $true
            }
            foreach ($x in @($c.Archivos | Sort-Object Bytes -Descending | Select-Object -First 1000)) {
                $f = if ($c.Total) { $x.Bytes / $c.Total } else { 0 }
                New-Elem -Nombre $x.Nombre -Bytes $x.Bytes -Info ('{0} {1,5:P0} {2,16}' -f (Get-Barra $f 10), $f, $x.Fecha.ToString('yyyy-MM-dd')) -RutaX $x.Ruta -Riesgo $x.Riesgo -Dato $x
            }
        )
        $its = @($its | Sort-Object Bytes -Descending)
        $k = $c.Ruta
        if (-not $its.Count) {
            [void](Show-Lista -Titulo 'Carpetas por tamaño' -Sub $k -Items @())
            if ($c.Padre) { $c = $c.Padre; continue } else { return }
        }
        $falta = if ($c.Error) { '  (sin permiso para leer todo)' } else { '' }
        $r = Show-Lista -Titulo 'Carpetas por tamaño' -Sub ("$k   Total: $(Format-Tam $c.Total)$falta") -Items $its -Explorador -Indice ([int]$pos[$k])
        $pos[$k] = $r.Indice
        switch ($r.Accion) {
            'Esc' { return }
            'Subir' { if ($c.Padre) { $c = $c.Padre } }
            'Enter' { if ($its[$r.Indice].Dir) { $c = $its[$r.Indice].Dato } }
            'Eliminar' { [void](Invoke-Eliminar -Items $its -Analisis $script:Analisis) }
        }
        if (-not $script:Analisis) { return }
    }
}
function Show-Pesados {
    if (-not (Confirm-Analisis)) { return }
    $tipos = @($script:Analisis.PorTipo() | ForEach-Object { $_.Nombre })
    $i = Show-Menu 'Archivos más pesados' '¿De qué tipo?' (@('Todos los tipos') + $tipos)
    if ($i -lt 0) { return }
    $t = if ($i -eq 0) { '' } else { $tipos[$i - 1] }
    $mins = 0, 10MB, 100MB, 500MB, 1GB
    $j = Show-Menu 'Archivos más pesados' 'Tamaño mínimo' @('Sin mínimo (los 500 más grandes)', '10 MB', '100 MB', '500 MB', '1 GB')
    if ($j -lt 0) { return }
    $l = @($script:Analisis.Buscar(500, [long]$mins[$j], $t, 0, $false) | ForEach-Object { ConvertTo-ElemArchivo $_ })
    Show-YEliminar -Titulo 'Archivos más pesados' -Sub "$(if ($t) { $t } else { 'Todos los tipos' }) · $script:Objetivo" -Items $l
}
function Show-Tipos {
    if (-not (Confirm-Analisis)) { return }
    while ($true) {
        $g = @($script:Analisis.PorTipo()); $tot = [Math]::Max([long]1, [long]$script:Analisis.Raiz.Total)
        $its = @(foreach ($x in $g) { New-Elem -Nombre $x.Nombre -Bytes $x.Bytes -Info ('{0} {1,5:P0} {2,11:N0} arch.' -f (Get-Barra ($x.Bytes / $tot) 25), ($x.Bytes / $tot), $x.Cuenta) })
        $r = Show-Lista -Titulo 'Espacio por tipo de archivo' -Sub 'Enter: ver los archivos de ese tipo' -Items $its -Menu
        if ($r.Accion -eq 'Esc') { return }
        $t = $g[$r.Indice].Nombre
        Show-YEliminar -Titulo $t -Sub 'Los 500 más grandes' -Items @($script:Analisis.Buscar(500, 0, $t, 0, $false) | ForEach-Object { ConvertTo-ElemArchivo $_ })
        if (-not $script:Analisis) { return }
    }
}
function Show-Antiguos {
    if (-not (Confirm-Analisis)) { return }
    $m = 6, 12, 24, 36
    $i = Show-Menu 'Archivos antiguos' 'Sin modificar desde hace...' @('6 meses', '1 año', '2 años', '3 años')
    if ($i -lt 0) { return }
    $l = @($script:Analisis.Buscar(1000, 1MB, '', (Get-Date).AddMonths(-$m[$i]).ToFileTime(), $true) | ForEach-Object { ConvertTo-ElemArchivo $_ })
    Show-YEliminar -Titulo "Archivos sin modificar desde hace $($m[$i]) meses" -Sub 'Más de 1 MB, hasta 1000. "Sin modificar" no significa sin usar: fotos y vídeos no cambian al abrirlos.' -Items $l
}
function Show-Vacias {
    if (-not (Confirm-Analisis)) { return }
    # Las de tus carpetas personales van primero; las demás pueden ser de programas y la tecla A no las marca.
    $pers = @($script:Descargas) + @('Desktop', 'MyDocuments', 'MyPictures', 'MyMusic', 'MyVideos' | ForEach-Object { [Environment]::GetFolderPath($_) })
    $l = @($script:Analisis.Vacias(20000) | ForEach-Object {
            $rv = $_.Ruta; $mia = $false
            foreach ($p in $pers) { if ([AuditorDisco.Proteccion]::Dentro($rv, $p)) { $mia = $true; break } }
            New-Elem -Nombre $rv -Bytes 0 -Info $(if ($mia) { '' } else { 'quizá de un programa' }) -RutaX $rv -Riesgo $_.Riesgo -Auto $mia -Dato $_ -Dir $true
        } | Sort-Object { -not $_.Auto } | Select-Object -First 2000)
    Show-YEliminar -Titulo 'Carpetas vacías' -Sub 'No contienen ningún archivo (ni en sus subcarpetas). No liberan espacio, solo ordenan.' -Items $l -Vacias
}
function Show-Duplicados {
    if (-not (Confirm-Analisis)) { return }
    $mins = 1MB, 10MB, 100MB
    $i = Show-Menu 'Archivos duplicados' 'Se comparan por contenido (SHA-256). Tamaño mínimo:' @('1 MB', '10 MB (más rápido)', '100 MB (muy rápido)')
    if ($i -lt 0) { return }
    $d = New-Object AuditorDisco.Duplicados
    Show-Titulo 'Buscando duplicados' 'Solo lectura. Pulsa Esc para cancelar.'
    $y = [Console]::CursorTop
    $d.Iniciar($script:Analisis.Candidatos([long]$mins[$i]))
    while (-not $d.Fin) {
        $f = if ($d.Total) { $d.Hechos / $d.Total } else { 0 }
        Write-Fila $y ('  {0} {1:P0}   {2} de {3}' -f (Get-Barra $f 30), $f, (Format-Tam $d.Hechos), (Format-Tam $d.Total)) 'White'
        Write-Fila ($y + 1) ('  ' + (Format-Corto $d.Actual ([Console]::WindowWidth - 4))) 'DarkGray'
        Start-Sleep -Milliseconds 120
        if ((Test-Tecla) -and (Read-Tecla).Key -eq 'Escape') { $d.Cancelar = $true }
    }
    if ($d.Cancelar) { return }
    if ($d.Falla) { Write-Host "  Error: $($d.Falla)" -ForegroundColor Red; Wait-Tecla; return }
    $its = New-Object Collections.ArrayList; $n = 0; $rec = [long]0
    foreach ($g in $d.Grupos) {
        $n++; $primero = $true
        foreach ($x in $g) {
            $it = ConvertTo-ElemArchivo $x
            $it.Grupo = $n; $it.Auto = -not $primero
            if ($primero) { $it.Info = 'más antiguo  ' + $it.Info } else { $rec += $x.Bytes; $it.Info = 'copia        ' + $it.Info }
            [void]$its.Add($it); $primero = $false
        }
        if ($its.Count -ge 3000) { break }
    }
    Show-YEliminar -Titulo 'Archivos duplicados' -Sub "$n grupos, hasta $(Format-Tam $rec) recuperables. A = marcar todas las copias menos la más antigua." -Items $its.ToArray() -AntesDeBorrar ${function:Protect-Duplicados}
}
function Protect-Duplicados([object[]]$L) {
    <# Nunca se borra la última copia: en cada grupo debe quedar una sin marcar, intacta e idéntica. #>
    Show-Titulo 'Verificando copias...' 'Se comprueba de nuevo el contenido antes de borrar.'
    $cambios = 0
    foreach ($g in @($L | Where-Object { $_.Grupo } | Group-Object Grupo)) {
        $mk = @($g.Group | Where-Object { $_.Marcado })
        if (-not $mk.Count) { continue }
        $huella = $null
        # Debe quedar una copia con el mismo contenido que las marcadas; si no, se conserva una.
        $deMarcado = [AuditorDisco.Duplicados]::HuellaCompleta($mk[0].Ruta)
        foreach ($q in @($g.Group | Where-Object { -not $_.Marcado })) {
            $hq = [AuditorDisco.Duplicados]::HuellaCompleta($q.Ruta)
            if ($hq -and $hq -eq $deMarcado) { $huella = $hq; break }
        }
        if (-not $huella) {
            $mk[0].Marcado = $false; $cambios++
            $huella = $deMarcado
            Write-Host "  Se conserva 1 copia del grupo #$($g.Name): $($mk[0].Ruta)" -ForegroundColor Yellow
        }
        foreach ($m in @($mk | Where-Object { $_.Marcado })) {
            if (-not $huella -or [AuditorDisco.Duplicados]::HuellaCompleta($m.Ruta) -ne $huella) {
                $m.Marcado = $false; $cambios++
                Write-Host "  Se desmarca (ya no es idéntico): $($m.Ruta)" -ForegroundColor Yellow
            }
        }
    }
    if ($cambios) { Wait-Tecla }
}

# ------------------------------------------------------------------ Pantallas: basura
function Get-Basura {
    <# Lista fija y revisada de ubicaciones. Es lo único que se borra definitivamente sin pasar por la Papelera. #>
    $L = $script:Local; $W = $script:Win
    $res = New-Object Collections.ArrayList
    function Add-B($Cat, $Dir, $Dias = 0, $Patron = '', $Rec = $true, $Proc = '', $Nota = '', [switch]$Sistema) {
        if ($Sistema -and -not $script:Admin) { return }
        if (-not $Dir -or -not (Test-Path -LiteralPath $Dir -PathType Container)) { return }
        # Si la carpeta es un enlace a otro sitio no se toca.
        $real = [AuditorDisco.Ops]::RutaReal($Dir)
        if (-not $real -or $real.TrimEnd('\') -ne $Dir.TrimEnd('\')) { return }
        [void]$res.Add([pscustomobject]@{ Cat = $Cat; Dir = $Dir; Dias = $Dias; Patron = $Patron; Rec = $Rec; Proc = $Proc; Nota = $Nota })
    }
    Add-B 'Temporales' "$L\Temp" 3 -Nota 'más de 3 días'
    Add-B 'Temporales' "$W\Temp" 3 -Nota 'más de 3 días' -Sistema
    Add-B 'Informes de error' "$L\CrashDumps"
    foreach ($s in 'ReportArchive', 'ReportQueue') {
        Add-B 'Informes de error' "$L\Microsoft\Windows\WER\$s"
        Add-B 'Informes de error' "$env:ProgramData\Microsoft\Windows\WER\$s" -Sistema
    }
    Add-B 'Volcados de memoria' "$W\Minidump" 0 '\.dmp$' -Sistema
    Add-B 'Volcados de memoria' "$W\LiveKernelReports" 0 '\.dmp$' -Sistema
    Add-B 'Volcados de memoria' $W 0 '^MEMORY\.DMP$' $false -Nota 'solo MEMORY.DMP' -Sistema
    Add-B 'Windows Update' "$W\SoftwareDistribution\Download" -Nota 'descargas de actualizaciones' -Sistema
    Add-B 'Registros Windows' "$W\Logs\CBS" 7 '\.(log|cab)$' $false -Nota 'más de 7 días' -Sistema
    Add-B 'Registros Windows' "$W\Logs\DISM" 7 '\.log$' $false -Nota 'más de 7 días' -Sistema
    Add-B 'Miniaturas' "$L\Microsoft\Windows\Explorer" 0 '^(thumb|icon)cache_.*\.db$' $false -Nota 'Windows las regenera'
    foreach ($s in 'D3DSCache', 'NVIDIA\DXCache', 'NVIDIA\GLCache', 'AMD\DxCache') { Add-B 'Caché gráfica' "$L\$s" }
    Add-B 'Caché de Internet' "$L\Microsoft\Windows\INetCache\IE"
    foreach ($b in @(
            @('Chrome', "$L\Google\Chrome\User Data", 'chrome'), @('Edge', "$L\Microsoft\Edge\User Data", 'msedge'),
            @('Brave', "$L\BraveSoftware\Brave-Browser\User Data", 'brave'), @('Vivaldi', "$L\Vivaldi\User Data", 'vivaldi'))) {
        if (-not (Test-Path -LiteralPath $b[1])) { continue }
        foreach ($pf in @(Get-ChildItem -LiteralPath $b[1] -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '^(Default|Profile \d+|Guest Profile)$' })) {
            foreach ($s in 'Cache', 'Code Cache', 'GPUCache') { Add-B "Caché de $($b[0])" (Join-Path $pf.FullName $s) -Proc $b[2] }
        }
        Add-B "Caché de $($b[0])" (Join-Path $b[1] 'ShaderCache') -Proc $b[2]
    }
    foreach ($o in 'Opera Stable', 'Opera GX Stable') {
        foreach ($s in 'Cache', 'Code Cache', 'GPUCache') {
            Add-B 'Caché de Opera' "$L\Opera Software\$o\$s" -Proc 'opera'
            Add-B 'Caché de Opera' "$L\Opera Software\$o\Default\$s" -Proc 'opera'
        }
    }
    foreach ($pf in @(Get-ChildItem -LiteralPath "$L\Mozilla\Firefox\Profiles" -Directory -ErrorAction Ignore)) {
        foreach ($s in 'cache2', 'startupCache') { Add-B 'Caché de Firefox' (Join-Path $pf.FullName $s) -Proc 'firefox' }
    }
    foreach ($s in 'Cache', 'Code Cache', 'GPUCache') { Add-B 'Caché de Discord' "$script:Roaming\discord\$s" -Proc 'Discord' }
    $res.ToArray()
}
function Get-ElemBasura {
    $abiertos = @{}; foreach ($p in Get-Process) { $abiertos[$p.ProcessName] = $true }
    foreach ($b in @(Get-Basura)) {
        $m = [AuditorDisco.Ops]::Limpiar($b.Dir, $b.Patron, $b.Rec, $b.Dias, $true)
        if ($m.Bytes -lt 1) { continue }
        $run = $b.Proc -and $abiertos[$b.Proc]
        $nota = if ($run) { 'ABIERTO' } else { $b.Nota }
        New-Elem -Nombre ('{0,-20} {1}' -f $b.Cat, $b.Dir) -Bytes $m.Bytes -Info ('{0} {1,9:N0} arch.' -f $nota, $m.Cuenta) -RutaX $b.Dir -Riesgo $(if ($run) { 2 } else { 0 }) -Dato $b -Dir $true -Aviso $(if ($run) { "Cierra $($b.Proc) por completo y vuelve a entrar en esta pantalla." } else { '' })
    }
    if ($script:Admin -and (Get-Command Delete-DeliveryOptimizationCache -ErrorAction SilentlyContinue)) {
        $ent = "$script:Win\ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"
        $m = [AuditorDisco.Ops]::Limpiar($ent, '', $true, 0, $true)
        if ($m.Bytes) { New-Elem -Nombre ('{0,-20} {1}' -f 'Optim. de entrega', $ent) -Bytes $m.Bytes -Info ('{0,9:N0} arch.' -f $m.Cuenta) -RutaX $ent -Dato 'DO' -Dir $true }
    }
    foreach ($d in @([IO.DriveInfo]::GetDrives() | Where-Object { $_.IsReady -and $_.DriveType -eq 'Fixed' })) {
        $q = [AuditorDisco.Ops]::Papelera($d.Name)
        if ($q[1]) { New-Elem -Nombre ('{0,-20} {1}' -f 'PAPELERA', $d.Name) -Bytes $q[0] -Info ('revísala antes {0,9:N0} elem.' -f $q[1]) -RutaX ($d.Name + '$Recycle.Bin') -Riesgo 1 -Auto $false -Dato 'PAP' -Dir $true -Aviso 'Incluye lo que hayas enviado desde esta herramienta. Vaciarla no se puede deshacer.' }
    }
}
function Show-Basura {
    while ($true) {
        Show-Titulo 'Buscando archivos basura...' 'Solo lectura, espera un momento.'
        $its = @(Get-ElemBasura | Sort-Object Bytes -Descending)
        $sub = "Encontrado: $(Format-Tam (Get-Suma $its))." + $(if ($script:Admin) { '' } else { ' Como administrador aparecen también las áreas del sistema.' })
        while ($true) {
            $r = Show-Lista -Titulo 'Archivos basura (borrado definitivo)' -Sub $sub -Items $its
            if ($r.Accion -ne 'Eliminar') { return }
            if (Invoke-Basura @($its | Where-Object { $_.Marcado })) { break }
        }
    }
}
function Invoke-Basura([object[]]$L) {
    Show-Titulo 'Confirmar limpieza'
    Show-Resumen $L 'BORRADO DEFINITIVO de su contenido' 'Red'
    if (@($L | Where-Object { $_.Dato -is [string] -and $_.Dato -eq 'PAP' }).Count) {
        $si = Read-Palabra 'Vaciar la Papelera NO se puede deshacer.'
    } else { $si = Read-SiNo '¿Estás dispuesto a eliminar el contenido de estas carpetas?' }
    if (-not $si) { Write-Host '  Cancelado, no se tocó nada.' -ForegroundColor DarkGray; Wait-Tecla; return $false }
    Write-Host ''
    Clear-Basura $L
    $true
}
function Clear-Basura([object[]]$L) {
    <# Borra sin preguntar: quien llama ya obtuvo la confirmación. #>
    $tot = [long]0
    foreach ($x in $L) {
        $b = $x.Dato; $res = 'OK'; $n = [long]0
        try {
            if ($b -is [string] -and $b -eq 'PAP') {
                $u = $x.Ruta.Substring(0, 3); $cod = [AuditorDisco.Ops]::VaciarPapelera($u)
                $q = [AuditorDisco.Ops]::Papelera($u); $n = [Math]::Max([long]0, [long]($x.Bytes - $q[0]))
                if ($q[1]) { $res = "Parcial (código $cod)" }
            }
            elseif ($b -is [string] -and $b -eq 'DO') { Delete-DeliveryOptimizationCache -Force -ErrorAction Stop | Out-Null; $n = $x.Bytes }
            elseif ($b.Proc -and (Get-Process -Name $b.Proc -ErrorAction SilentlyContinue)) { $res = 'Omitido: el programa está abierto' }
            else {
                $parados = @()
                try {
                    if ($b.Cat -eq 'Windows Update') {
                        foreach ($sv in 'wuauserv', 'bits') {
                            $o = Get-Service $sv -ErrorAction SilentlyContinue
                            if ($o -and $o.Status -eq 'Running') { Stop-Service $sv -Force -ErrorAction Stop; $parados += $sv }
                        }
                    }
                    $m = [AuditorDisco.Ops]::Limpiar($b.Dir, $b.Patron, $b.Rec, $b.Dias, $false)
                    $n = $m.Bytes
                    if ($m.Fallos) { $res = "Parcial: $($m.Fallos) en uso" }
                } finally { foreach ($sv in $parados) { Start-Service $sv -ErrorAction SilentlyContinue } }
            }
        } catch { $res = "FALLO: $($_.Exception.Message)" }
        $tot += $n
        Write-Historial 'Basura (definitivo)' $x.Ruta $n $res
        Write-Host ('  {0,10}  {1}  {2}' -f (Format-Tam $n), (Format-Corto $x.Ruta 60), $res) -ForegroundColor $(if ($res -eq 'OK') { 'Green' } else { 'DarkYellow' })
    }
    $script:Liberado += $tot
    $script:Analisis = $null
    Write-Host ''; Write-Host "  Liberado: $(Format-Tam $tot)" -ForegroundColor Green
    Wait-Tecla
}

# ------------------------------------------------------------------ Limpieza automática
function Get-GruposAuto([object[]]$Elems) {
    <# Lista blanca: solo entra lo que está aquí. Quedan fuera Papelera, caché gráfica y Windows Update. #>
    $def = [ordered]@{
        'Archivos temporales'         = @('^Temporales$', 'Restos de programas e instalaciones, de más de 3 días. Nadie los usa ya.')
        'Caché de navegadores'        = @('^Caché de (Chrome|Edge|Brave|Vivaldi|Opera|Firefox|Internet)$', 'Alguna web tardará un poco más la primera vez. No cierra sesiones ni borra contraseñas o historial.')
        'Caché de Discord'            = @('^Caché de Discord$', 'Las imágenes se vuelven a descargar. Tus mensajes y tu cuenta no se tocan.')
        'Miniaturas'                  = @('^Miniaturas$', 'Windows las vuelve a crear al abrir las carpetas. Tus fotos no se tocan.')
        'Informes de error'           = @('^Informes de error$', 'Datos de programas que fallaron. Solo sirven para diagnosticar esos fallos.')
        'Volcados de memoria'         = @('^Volcados de memoria$', 'Copias de la memoria tras un pantallazo azul. Solo sirven para diagnosticarlo.')
        'Registros de Windows'        = @('^Registros Windows$', 'Anotaciones de mantenimiento, de más de 7 días.')
        'Optimización de entrega'     = @('^DO$', 'Trozos de actualizaciones guardados para otros equipos. Se bajan otra vez si hacen falta.')
    }
    foreach ($k in $def.Keys) {
        $re = $def[$k][0]
        $els = @($Elems | Where-Object { $_ -and $(if ($_.Dato -is [string]) { $_.Dato } else { $_.Dato.Cat }) -match $re })
        if (-not $els.Count) { continue }
        $listos = @($els | Where-Object { $_.Riesgo -eq 0 })
        $abiertos = @($els | Where-Object { $_.Riesgo -ne 0 } | ForEach-Object { $_.Dato.Proc } | Select-Object -Unique)
        [pscustomobject]@{ Nombre = $k; Texto = $def[$k][1]; Elems = $listos; Bytes = (Get-Suma $listos); Abiertos = $abiertos }
    }
}
function Show-Automatica {
    Show-Titulo 'Limpieza automática' 'Buscando basura segura... (solo lectura)'
    $grupos = @(Get-GruposAuto @(Get-ElemBasura))
    $elems = @($grupos | ForEach-Object { $_.Elems } | Sort-Object Bytes -Descending)
    $abiertos = @($grupos | ForEach-Object { $_.Abiertos } | Select-Object -Unique)
    while ($true) {
        Show-Titulo 'Limpieza automática' 'Borra definitivamente solo basura que se puede eliminar sin preocuparse.'
        $an = [Console]::WindowWidth - 16
        foreach ($g in $grupos) {
            if (-not $g.Elems.Count) { continue }
            Write-Host ('  {0,10}  {1}' -f (Format-Tam $g.Bytes), $g.Nombre) -ForegroundColor White
            Write-Host ('              ' + (Format-Corto $g.Texto $an)) -ForegroundColor DarkGray
        }
        if ($abiertos.Count) { Write-Host ''; Write-Host "  Se omite por estar abierto: $($abiertos -join ', '). Ciérralo si quieres limpiarlo también." -ForegroundColor Yellow }
        if (-not $elems.Count) { Write-Host '  No hay basura que limpiar ahora mismo.' -ForegroundColor Green; Wait-Tecla; return }
        Write-Host ''
        Write-Host '  NO se toca: tus archivos, Descargas, Papelera, programas, caché gráfica ni Windows Update.' -ForegroundColor Cyan
        if (-not $script:Admin) { Write-Host '  Como administrador también se limpian las áreas del sistema.' -ForegroundColor DarkGray }
        Write-Host ''
        Write-Host "  Se liberarán unos $(Format-Tam (Get-Suma $elems)). ¿Estás dispuesto a eliminarlo? [S] Sí  [N] No  [V] Ver carpetas " -NoNewline -ForegroundColor Yellow
        $k = ''
        while ($k -notin 'S', 'N', 'V', 'Escape') { $k = (Read-Tecla).Key.ToString() }
        if ($k -eq 'V') { [void](Show-Lista -Titulo 'Carpetas que se limpiarán' -Sub 'Se borra su contenido, no la carpeta.' -Items $elems -SoloVer); continue }
        if ($k -ne 'S') { Write-Host 'No'; Write-Host ''; Write-Host '  Cancelado, no se tocó nada.' -ForegroundColor DarkGray; Wait-Tecla; return }
        Show-Titulo 'Limpiando...'
        Clear-Basura $elems
        return
    }
}

# ------------------------------------------------------------------ Pantallas: Descargas
function Get-InfoDescargas($An) {
    $reInst = '\.(exe|msi|msix|msixbundle|appx|appxbundle|iso)$'
    $reComp = '\.(zip|rar|7z|tar|gz|tgz|xz)$'
    $reParc = '\.(crdownload|part|partial|opdownload|download)$'
    $l = @(
        foreach ($h in $An.Raiz.Hijas) {
            $f = try { [IO.Directory]::GetLastWriteTime($h.Ruta) } catch { [DateTime]::MinValue }
            $it = New-Elem -Nombre ($h.Nombre + '\') -Bytes $h.Total -Info $f.ToString('yyyy-MM-dd') -RutaX $h.Ruta -Riesgo $h.Riesgo -Dato $h -Dir $true
            $it.Fecha = $f; $it
        }
        foreach ($x in $An.Raiz.Archivos) {
            if ($x.Nombre -eq 'desktop.ini') { continue }
            # Cuenta la fecha más reciente entre llegada y modificación.
            $f = $x.Fecha; try { $c = [IO.File]::GetCreationTime($x.Ruta); if ($c -gt $f) { $f = $c } } catch { }
            $it = New-Elem -Nombre $x.Nombre -Bytes $x.Bytes -Info $f.ToString('yyyy-MM-dd') -RutaX $x.Ruta -Riesgo $x.Riesgo -Dato $x
            $it.Fecha = $f; $it
        }
    )
    $l = @($l | Sort-Object Bytes -Descending)
    $hoy = Get-Date
    $dirs = @{}; $noms = @{}
    foreach ($x in $l) { $nm = $x.Nombre.TrimEnd('\'); $noms[$nm] = $true; if ($x.Dir) { $dirs[$nm] = $true } }
    $arch = @($l | Where-Object { -not $_.Dir })
    [ordered]@{
        'Todo'                                     = $l
        'Instaladores e ISO'                       = @($arch | Where-Object { $_.Nombre -match $reInst })
        'Comprimidos'                              = @($arch | Where-Object { $_.Nombre -match $reComp })
        'Comprimidos con carpeta del mismo nombre' = @($arch | Where-Object { $_.Nombre -match $reComp -and $dirs[[IO.Path]::GetFileNameWithoutExtension($_.Nombre)] })
        'Descargas incompletas (más de 1 día)'     = @($arch | Where-Object { $_.Nombre -match $reParc -and $_.Fecha -lt $hoy.AddDays(-1) })
        'Nombre repetido, tipo "archivo (1)"'      = @($arch | Where-Object { $_.Nombre -match '^(.+?) ?\(\d+\)(\.[^.]+)?$' -and $noms[($Matches[1] + $Matches[2])] })
        'Con más de 3 meses'                       = @($l | Where-Object { $_.Fecha -lt $hoy.AddMonths(-3) })
        'Con más de 1 año'                         = @($l | Where-Object { $_.Fecha -lt $hoy.AddYears(-1) })
        'Más de 100 MB'                            = @($l | Where-Object { $_.Bytes -ge 100MB })
    }
}
function Show-Descargas {
    $real = if (Test-Path -LiteralPath $script:Descargas) { [AuditorDisco.Ops]::RutaReal($script:Descargas) }
    if (-not $real) { Show-Titulo 'Descargas'; Write-Host "  No se puede abrir $script:Descargas"; Wait-Tecla; return }
    $an = Start-Analisis $real 'Analizando Descargas:'
    if (-not $an) { return }
    $pos = 0
    while ($true) {
        $g = Get-InfoDescargas $an
        $tot = [Math]::Max([long]1, [long]$an.Raiz.Total); $claves = @($g.Keys)
        $its = @(
            foreach ($k in $claves) {
                $s = Get-Suma $g[$k]
                New-Elem -Nombre $k -Bytes $s -Info ('{0} {1,5:P0} {2,6:N0} elem.' -f (Get-Barra ($s / $tot) 20), ($s / $tot), @($g[$k]).Count)
            }
            New-Elem -Nombre 'Por tipo de archivo (incluye subcarpetas)' -Bytes -1
            New-Elem -Nombre 'Exportar este reporte a HTML' -Bytes -1
        )
        $r = Show-Lista -Titulo 'Reporte de Descargas' -Sub "$real   $(Format-Tam $an.Raiz.Total) en $($an.Raiz.Cuenta) archivos" -Items $its -Menu -Indice $pos
        if ($r.Accion -eq 'Esc') { return }
        $pos = $r.Indice
        if ($pos -lt $claves.Count) {
            Show-YEliminar -Titulo "Descargas: $($claves[$pos])" -Sub 'Lo que elimines va a la Papelera.' -Items $g[$claves[$pos]] -Analisis $an
        }
        elseif ($pos -eq $claves.Count) {
            $t = @($an.PorTipo() | ForEach-Object { New-Elem -Nombre $_.Nombre -Bytes $_.Bytes -Info ('{0} {1,5:P0} {2,8:N0} arch.' -f (Get-Barra ($_.Bytes / $tot) 20), ($_.Bytes / $tot), $_.Cuenta) })
            [void](Show-Lista -Titulo 'Descargas por tipo' -Sub $real -Items $t -SoloVer)
        }
        else { Show-Guardado (Export-Descargas $an $g $real) }
    }
}

# ------------------------------------------------------------------ Reportes HTML
function ConvertTo-H([string]$T) { [Net.WebUtility]::HtmlEncode($T) }
function Get-TablaHtml([string]$Titulo, [string[]]$Cab, [object[]]$Filas) {
    $s = New-Object Text.StringBuilder
    [void]$s.Append("<h2>$(ConvertTo-H $Titulo)</h2>")
    if (-not @($Filas).Count) { return $s.Append('<p class="g">Sin elementos.</p>').ToString() }
    [void]$s.Append('<div class="t"><table><tr>' + (($Cab | ForEach-Object { "<th>$(ConvertTo-H $_)</th>" }) -join '') + '</tr>')
    foreach ($f in $Filas) { [void]$s.Append('<tr>' + (($f | ForEach-Object { "<td>$(ConvertTo-H $_)</td>" }) -join '') + '</tr>') }
    $s.Append('</table></div>').ToString()
}
function Save-Html([string]$Nombre, [string]$Titulo, [string]$Cuerpo) {
    $f = Join-Path (Get-DirReportes) ("{0}_{1}.html" -f $Nombre, (Get-Date -Format 'yyyyMMdd_HHmmss'))
    $css = ':root{color-scheme:light dark}body{font:15px/1.5 Segoe UI,sans-serif;max-width:1100px;margin:2rem auto;padding:0 1rem;background:#fff;color:#1b1f24}h1{margin-bottom:0}h2{margin-top:2rem;font-size:1.1rem}.g{color:#6b7280}.t{overflow-x:auto}table{border-collapse:collapse;width:100%}th,td{text-align:left;padding:.35rem .6rem;border-bottom:1px solid #8884}td:first-child{white-space:nowrap;font-variant-numeric:tabular-nums}td:last-child{word-break:break-all}@media(prefers-color-scheme:dark){body{background:#14171c;color:#e5e7eb}}'
    $h = "<!doctype html><html lang=`"es`"><meta charset=`"utf-8`"><meta name=`"viewport`" content=`"width=device-width`"><title>$(ConvertTo-H $Titulo)</title><style>$css</style><h1>$(ConvertTo-H $Titulo)</h1><p class=`"g`">$(Get-Date -Format 'yyyy-MM-dd HH:mm')</p>$Cuerpo</html>"
    [IO.File]::WriteAllText($f, $h, (New-Object Text.UTF8Encoding $false))
    $f
}
function Show-Guardado([string]$F) {
    if (-not $F) { return }
    Show-Titulo 'Reporte guardado'
    Write-Host "  $F" -ForegroundColor Green
    if (Read-SiNo '¿Abrirlo ahora?') { Start-Process -FilePath $F }
}
function Export-Descargas($An, $G, [string]$R) {
    $c = Get-TablaHtml 'Resumen' @('Tamaño', 'Elementos', 'Grupo') @(foreach ($k in $G.Keys) { , @((Format-Tam (Get-Suma $G[$k])), "$(@($G[$k]).Count)", $k) })
    $c += Get-TablaHtml 'Por tipo' @('Tamaño', 'Archivos', 'Tipo') @(foreach ($t in $An.PorTipo()) { , @((Format-Tam $t.Bytes), "$($t.Cuenta)", $t.Nombre) })
    foreach ($k in $G.Keys) {
        $c += Get-TablaHtml "$k (hasta 100)" @('Tamaño', 'Fecha', 'Ruta') @(foreach ($x in @($G[$k] | Select-Object -First 100)) { , @((Format-Tam $x.Bytes), $x.Info, $x.Ruta) })
    }
    Save-Html 'descargas' "Reporte de Descargas: $R" $c
}
function Export-Reporte {
    if (-not (Confirm-Analisis)) { return }
    $an = $script:Analisis
    $c = Get-TablaHtml 'Discos' @('Unidad', 'Total', 'Libre', 'Usado') @(foreach ($d in @([IO.DriveInfo]::GetDrives() | Where-Object { $_.IsReady })) { , @($d.Name, (Format-Tam $d.TotalSize), (Format-Tam $d.TotalFreeSpace), ('{0:P0}' -f (1 - $d.TotalFreeSpace / $d.TotalSize))) })
    $c += Get-TablaHtml 'Carpetas del primer nivel' @('Tamaño', 'Archivos', 'Carpeta') @(foreach ($x in @($an.Raiz.Hijas | Sort-Object Total -Descending)) { , @((Format-Tam $x.Total), "$($x.Cuenta)", $x.Ruta) })
    $c += Get-TablaHtml 'Las 50 carpetas más grandes' @('Tamaño', 'Archivos', 'Carpeta') @(foreach ($x in $an.CarpetasGrandes(50)) { , @((Format-Tam $x.Total), "$($x.Cuenta)", $x.Ruta) })
    $c += Get-TablaHtml 'Los 100 archivos más grandes' @('Tamaño', 'Modificado', 'Archivo') @(foreach ($x in $an.Buscar(100, 0, '', 0, $false)) { , @((Format-Tam $x.Bytes), $x.Fecha.ToString('yyyy-MM-dd'), $x.Ruta) })
    $c += Get-TablaHtml 'Por tipo de archivo' @('Tamaño', 'Archivos', 'Tipo') @(foreach ($x in $an.PorTipo()) { , @((Format-Tam $x.Bytes), "$($x.Cuenta)", $x.Nombre) })
    if ($an.SinAcceso) { $c += "<p class=`"g`">$($an.SinAcceso) carpetas no se pudieron leer por permisos.</p>" }
    Save-Html 'disco' "Auditoría de $script:Objetivo" $c
}

# ------------------------------------------------------------------ Consejos (solo lectura)
function Show-Consejos {
    Show-Titulo 'Consejos y estado del disco' 'Solo informa, no cambia nada.'
    try {
        foreach ($d in Get-PhysicalDisk -ErrorAction Stop) {
            Write-Host ('  Disco: {0}  {1}  {2}  Salud: {3}' -f $d.FriendlyName, $d.MediaType, (Format-Tam $d.Size), $d.HealthStatus) -ForegroundColor $(if ($d.HealthStatus -eq 'Healthy') { 'Green' } else { 'Red' })
        }
    } catch { Write-Host '  No se pudo leer la salud del disco.' -ForegroundColor DarkGray }
    Write-Host ''
    $u = $script:Win.Substring(0, 3)
    foreach ($q in @(
            @('hiberfil.sys', 'Hibernación. Se quita (como administrador) con: powercfg /h off. Pierdes hibernar e inicio rápido.'),
            @('pagefile.sys', 'Memoria virtual. Windows la administra; conviene no tocarla.'),
            @('swapfile.sys', 'Memoria virtual de apps. No tocar.'))) {
        $f = @([IO.Directory]::GetFiles($u, $q[0]))
        if ($f.Count) { Write-Host ('  {0,10}  {1}{2}' -f (Format-Tam (New-Object IO.FileInfo $f[0]).Length), $u, $q[0]) -ForegroundColor White; Write-Host "              $($q[1])" -ForegroundColor DarkGray }
    }
    if (Test-Path -LiteralPath "${u}Windows.old") { Write-Host "  ${u}Windows.old" -ForegroundColor White; Write-Host '              Instalación anterior. Quítala en Configuración > Sistema > Almacenamiento > Archivos temporales.' -ForegroundColor DarkGray }
    if ($script:Admin) {
        foreach ($s in @(Get-CimInstance Win32_ShadowStorage -ErrorAction SilentlyContinue)) {
            Write-Host ('  {0,10}  Puntos de restauración' -f (Format-Tam $s.AllocatedSpace)) -ForegroundColor White
            Write-Host '              Se ajustan en Propiedades del sistema > Protección del sistema.' -ForegroundColor DarkGray
        }
    }
    foreach ($d in @([IO.DriveInfo]::GetDrives() | Where-Object { $_.IsReady -and $_.DriveType -eq 'Fixed' })) {
        if ($d.TotalFreeSpace / $d.TotalSize -lt 0.1) { Write-Host ''; Write-Host "  $($d.Name) tiene menos del 10 % libre." -ForegroundColor Red }
    }
    Wait-Tecla
}
function Show-Historial {
    $f = Join-Path (Get-DirReportes) 'historial.csv'
    if (-not (Test-Path -LiteralPath $f)) { Show-Titulo 'Historial'; Write-Host '  Aún no has eliminado nada.'; Wait-Tecla; return }
    $l = @(Import-Csv -LiteralPath $f -Encoding UTF8 | Select-Object -Last 500); [array]::Reverse($l)
    $its = @($l | ForEach-Object { New-Elem -Nombre ('{0}  {1,-20} {2}' -f $_.Fecha, $_.Accion, $_.Ruta) -Bytes ([long]$_.Bytes) -Info $_.Resultado -RutaX $_.Ruta })
    [void](Show-Lista -Titulo 'Historial de eliminaciones' -Sub $f -Items $its -SoloVer)
}
function Restart-Admin {
    try {
        if ($env:AUDITOR_DISCO_EXE -and (Test-Path -LiteralPath $env:AUDITOR_DISCO_EXE)) {
            $arg = if ($script:Objetivo) { "-Ruta `"$($script:Objetivo -replace '\\$', '\\')`"" } else { '' }
            if ($arg) { Start-Process $env:AUDITOR_DISCO_EXE -Verb RunAs -ArgumentList $arg -ErrorAction Stop }
            else { Start-Process $env:AUDITOR_DISCO_EXE -Verb RunAs -ErrorAction Stop }
        } else {
            $arg = "-NoProfile -STA -ExecutionPolicy Bypass -File `"$PSCommandPath`""
            if ($script:Objetivo) { $arg += " -Ruta `"$($script:Objetivo -replace '\\$', '\\')`"" }
            Start-Process (Get-Process -Id $PID).Path -Verb RunAs -ArgumentList $arg -ErrorAction Stop
        }
        return $true
    } catch { Show-Titulo 'Administrador'; Write-Host '  No se concedió el permiso; se continúa sin administrador.' -ForegroundColor Yellow; Wait-Tecla; return $false }
}

# ------------------------------------------------------------------ Menú principal
function Start-Auditor([string]$Inicio) {
    if ([Console]::IsInputRedirected -or $Host.Name -like '*ISE*') { Write-Host 'Ejecuta esta herramienta en una ventana de consola (no en ISE).'; exit 1 }
    $cv = [Console]::OutputEncoding
    try {
        [Console]::OutputEncoding = [Text.Encoding]::UTF8
        [Console]::CursorVisible = $false
        $Host.UI.RawUI.WindowTitle = 'Auditor de Disco'
        if ($Inicio) { $script:Objetivo = Resolve-Objetivo $Inicio }
        if (-not $script:Objetivo) { $script:Objetivo = Select-Objetivo }
        $pos = 0
        while ($true) {
            $ops = [ordered]@{
                'LIMPIEZA AUTOMÁTICA (basura segura, en un paso)' = { Show-Automatica }
                'Archivos basura (temporales, cachés, Papelera)' = { Show-Basura }
                'Archivos más pesados'                           = { Show-Pesados }
                'Carpetas por tamaño (explorar)'                 = { Show-Explorador }
                'Espacio por tipo de archivo'                    = { Show-Tipos }
                'Reporte de la carpeta Descargas'                = { Show-Descargas }
                'Archivos duplicados'                            = { Show-Duplicados }
                'Archivos antiguos'                              = { Show-Antiguos }
                'Carpetas vacías'                                = { Show-Vacias }
                'Consejos y salud del disco'                     = { Show-Consejos }
                'Exportar reporte completo a HTML'               = { Show-Guardado (Export-Reporte) }
                'Historial de eliminaciones'                     = { Show-Historial }
                'Cambiar disco o carpeta'                        = { $nuevo = Select-Objetivo; if ($nuevo) { $script:Objetivo = $nuevo; $script:Analisis = $null } }
                'Volver a analizar'                              = { $script:Analisis = $null; [void](Confirm-Analisis) }
            }
            if (-not $script:Admin) { $ops['Reiniciar como administrador'] = { if (Restart-Admin) { $script:Salir = $true } } }
            $ops['Salir'] = { $script:Salir = $true }
            $obj = if ($script:Objetivo) { $script:Objetivo } else { '(sin elegir)' }
            $info = ''
            if ($script:Objetivo -match '^[A-Za-z]:') {
                $d = New-Object IO.DriveInfo $script:Objetivo.Substring(0, 2)
                if ($d.IsReady) { $fr = 1 - $d.TotalFreeSpace / $d.TotalSize; $info = '{0} {1:P0} usado, {2} libres' -f (Get-Barra $fr 20), $fr, (Format-Tam $d.TotalFreeSpace) }
            }
            $adm = if ($script:Admin) { 'administrador' } else { 'sin administrador' }
            $est = if ($script:Analisis) { "analizado $($script:FechaAnalisis.ToString('HH:mm'))" } else { 'sin analizar' }
            $lib = if ($script:Liberado) { " · liberado $(Format-Tam $script:Liberado)" } else { '' }
            $sel = Show-Menu "AUDITOR DE DISCO · $obj  $info" "$adm · $est$lib" @($ops.Keys) $pos
            if ($sel -lt 0) { Show-Titulo 'Salir'; if (Read-SiNo '¿Salir de la herramienta?') { break } else { continue } }
            $pos = $sel
            $script:Salir = $false
            try { [void](& $ops[[int]$sel]) }
            catch { Show-Titulo 'Error inesperado'; Write-Host "  $($_.Exception.Message)" -ForegroundColor Red; Write-Host "  $($_.ScriptStackTrace)" -ForegroundColor DarkGray; Wait-Tecla }
            if ($script:Salir) { break }
        }
    } finally {
        [Console]::CursorVisible = $true
        try { [Console]::OutputEncoding = $cv } catch { }
        Clear-Host
        if ($script:Liberado) { Write-Host "Espacio liberado en esta sesión: $(Format-Tam $script:Liberado)" -ForegroundColor Green }
    }
}

if ($MyInvocation.InvocationName -ne '.') { Start-Auditor $Ruta }
