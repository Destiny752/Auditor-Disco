using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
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
        public static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, StringBuilder b, uint n, uint f);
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
                return Dentro(p, Usuarios + "\\Public") ? 1 : 2;
            foreach (string c in Precaucion) if (Dentro(p, c)) return 1;
            return 0;
        }
    }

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

        public void Quitar(Archivo a)
        {
            if (a == null || a.Dir == null || !a.Dir.Archivos.Remove(a)) return;
            for (Carpeta c = a.Dir; c != null; c = c.Padre) { c.Total -= a.Bytes; c.Cuenta--; }
            Bytes -= a.Bytes; NArchivos--;
        }

        public void Quitar(Carpeta k)
        {
            if (k == null || k.Padre == null || !k.Padre.Hijas.Remove(k)) return;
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

        public static string HuellaCompleta(string ruta) { string id; return new Duplicados().Hash(ruta, long.MaxValue, out id); }
    }

    public class Limpieza { public long Bytes; public long Cuenta; public long Fallos; }

    public static class Ops
    {
        public static bool Existe(string p) { return Nat.GetFileAttributesW(Nat.Long(p)) != 0xFFFFFFFF; }

        public static string RutaReal(string p)
        {
            using (SafeFileHandle h = Nat.CreateFileW(Nat.Long(p), 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero))
            {
                if (h.IsInvalid) return null;
                StringBuilder b = new StringBuilder(33000);
                uint n = Nat.GetFinalPathNameByHandleW(h, b, (uint)b.Capacity, 0);
                if (n == 0 || n >= b.Capacity) return null;
                string s = b.ToString();
                if (s.StartsWith(@"\\?\UNC\")) return @"\\" + s.Substring(8);
                return s.StartsWith(@"\\?\") ? s.Substring(4) : s;
            }
        }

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
                    if (!sim && rx == null && d.Create < corte) Nat.RemoveDirectoryW(Nat.Long(p));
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

        public static int APapelera(string ruta)
        {
            Nat.ShOp op = new Nat.ShOp();
            op.hwnd = Nat.GetConsoleWindow(); op.func = 3; op.from = ruta + "\0";
            op.flags = 0x40 | 0x10 | 0x4 | 0x400 | 0x4000;
            int r = Nat.SHFileOperationW(ref op);
            return r != 0 ? r : (op.aborted != 0 ? -1 : 0);
        }

        public static bool BorrarDefinitivo(string ruta)
        {
            uint a = Nat.GetFileAttributesW(Nat.Long(ruta));
            if (a == 0xFFFFFFFF) return false;
            if ((a & 0x400) != 0) return false;
            if ((a & 0x10) == 0)
            {
                if ((a & 1) != 0) Nat.SetFileAttributesW(Nat.Long(ruta), 0x80);
                return Nat.DeleteFileW(Nat.Long(ruta));
            }
            bool ok;
            foreach (Nat.FindData d in Nat.List(ruta, out ok)) BorrarDefinitivo(Nat.Join(ruta, d.Name));
            return Nat.RemoveDirectoryW(Nat.Long(ruta));
        }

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

    public class Elem
    {
        public string Nombre = "";
        public long Bytes;
        public string Info = "";
        public string Ruta = "";
        public int Riesgo;
        public bool Auto = true;
        public object Dato;
        public bool Dir;
        public bool Marcado;
        public int Grupo;
        public string Aviso = "";
        public DateTime Fecha;
    }

    public class BasuraDef
    {
        public string Cat;
        public string Dir;
        public double Dias;
        public string Patron;
        public bool Rec = true;
        public string Proc;
        public string Nota;
    }

    public class GrupoAuto
    {
        public string Nombre;
        public string Texto;
        public List<Elem> Elems;
        public long Bytes;
        public List<string> Abiertos;
    }
}
