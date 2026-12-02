using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace AuditorDisco
{
    internal static class Screens
    {
        public static void ShowExplorador()
        {
            if (!Actions.ConfirmAnalisis()) return;
            Carpeta c = AppState.Analisis.Raiz;
            Dictionary<string, int> pos = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            while (true)
            {
                List<Elem> its = new List<Elem>();
                foreach (Carpeta h in c.Hijas)
                {
                    double f = c.Total > 0 ? (double)h.Total / c.Total : 0.0;
                    its.Add(new Elem
                    {
                        Nombre = h.Nombre + "\\",
                        Bytes = h.Total,
                        Info = string.Format("{0} {1,5:P0} {2,10:N0} arch.", Tui.GetBarra(f, 10), f, h.Cuenta),
                        Ruta = h.Ruta,
                        Riesgo = h.Riesgo,
                        Dato = h,
                        Dir = true
                    });
                }

                List<Archivo> archs = new List<Archivo>(c.Archivos);
                archs.Sort(delegate(Archivo a, Archivo b) { return b.Bytes.CompareTo(a.Bytes); });
                int archLim = Math.Min(1000, archs.Count);
                for (int i = 0; i < archLim; i++)
                {
                    Archivo x = archs[i];
                    double f = c.Total > 0 ? (double)x.Bytes / c.Total : 0.0;
                    its.Add(new Elem
                    {
                        Nombre = x.Nombre,
                        Bytes = x.Bytes,
                        Info = string.Format("{0} {1,5:P0} {2,16}", Tui.GetBarra(f, 10), f, x.Fecha.ToString("yyyy-MM-dd")),
                        Ruta = x.Ruta,
                        Riesgo = x.Riesgo,
                        Dato = x
                    });
                }

                its.Sort(delegate(Elem a, Elem b) { return b.Bytes.CompareTo(a.Bytes); });
                string k = c.Ruta;
                if (its.Count == 0)
                {
                    Tui.ShowLista("Carpetas por tamaño", k, its);
                    if (c.Padre != null) { c = c.Padre; continue; }
                    return;
                }

                string falta = c.Error ? "  (sin permiso para leer todo)" : "";
                int idx = 0;
                pos.TryGetValue(k, out idx);
                ResultadoLista r = Tui.ShowLista("Carpetas por tamaño", string.Format("{0}   Total: {1}{2}", k, Tui.FormatTam(c.Total), falta),
                    its, false, true, false, idx);
                pos[k] = r.Indice;

                switch (r.Accion)
                {
                    case AccionLista.Esc: return;
                    case AccionLista.Subir: if (c.Padre != null) c = c.Padre; break;
                    case AccionLista.Enter: if (its[r.Indice].Dir) c = (Carpeta)its[r.Indice].Dato; break;
                    case AccionLista.Eliminar: Actions.InvokeEliminar(its, false, AppState.Analisis); break;
                }
                if (AppState.Analisis == null) return;
            }
        }

        public static void ShowPesados()
        {
            if (!Actions.ConfirmAnalisis()) return;
            List<Grupo> porTipo = AppState.Analisis.PorTipo();
            List<string> tipos = new List<string>();
            foreach (Grupo g in porTipo) tipos.Add(g.Nombre);

            List<string> menuTipos = new List<string>();
            menuTipos.Add("Todos los tipos");
            menuTipos.AddRange(tipos);
            int i = Tui.ShowMenu("Archivos más pesados", "¿De qué tipo?", menuTipos);
            if (i < 0) return;
            string t = i == 0 ? "" : tipos[i - 1];

            long[] mins = new[] { 0L, 10L * 1024 * 1024, 100L * 1024 * 1024, 500L * 1024 * 1024, 1024L * 1024 * 1024 };
            int j = Tui.ShowMenu("Archivos más pesados", "Tamaño mínimo",
                new[] { "Sin mínimo (los 500 más grandes)", "10 MB", "100 MB", "500 MB", "1 GB" });
            if (j < 0) return;

            List<Elem> l = new List<Elem>();
            foreach (Archivo a in AppState.Analisis.Buscar(500, mins[j], t, 0, false)) l.Add(Tui.ConvertToElemArchivo(a));
            Actions.ShowYEliminar("Archivos más pesados", (string.IsNullOrEmpty(t) ? "Todos los tipos" : t) + " · " + AppState.Objetivo, l);
        }

        public static void ShowTipos()
        {
            if (!Actions.ConfirmAnalisis()) return;
            while (true)
            {
                List<Grupo> g = AppState.Analisis.PorTipo();
                long tot = Math.Max(1L, AppState.Analisis.Raiz.Total);
                List<Elem> its = new List<Elem>();
                foreach (Grupo x in g)
                {
                    double frac = (double)x.Bytes / tot;
                    its.Add(new Elem
                    {
                        Nombre = x.Nombre,
                        Bytes = x.Bytes,
                        Info = string.Format("{0} {1,5:P0} {2,11:N0} arch.", Tui.GetBarra(frac, 25), frac, x.Cuenta)
                    });
                }

                ResultadoLista r = Tui.ShowLista("Espacio por tipo de archivo", "Enter: ver los archivos de ese tipo", its, true);
                if (r.Accion == AccionLista.Esc) return;
                string t = g[r.Indice].Nombre;
                List<Elem> l = new List<Elem>();
                foreach (Archivo a in AppState.Analisis.Buscar(500, 0, t, 0, false)) l.Add(Tui.ConvertToElemArchivo(a));
                Actions.ShowYEliminar(t, "Los 500 más grandes", l);
                if (AppState.Analisis == null) return;
            }
        }

        public static void ShowAntiguos()
        {
            if (!Actions.ConfirmAnalisis()) return;
            int[] m = new[] { 6, 12, 24, 36 };
            int i = Tui.ShowMenu("Archivos antiguos", "Sin modificar desde hace...", new[] { "6 meses", "1 año", "2 años", "3 años" });
            if (i < 0) return;

            long corte = DateTime.Now.AddMonths(-m[i]).ToFileTime();
            List<Elem> l = new List<Elem>();
            foreach (Archivo a in AppState.Analisis.Buscar(1000, 1024L * 1024L, "", corte, true)) l.Add(Tui.ConvertToElemArchivo(a));
            Actions.ShowYEliminar("Archivos sin modificar desde hace " + m[i] + " meses",
                "Más de 1 MB, hasta 1000. \"Sin modificar\" no significa sin usar: fotos y vídeos no cambian al abrirlos.", l);
        }

        public static void ShowVacias()
        {
            if (!Actions.ConfirmAnalisis()) return;
            List<string> pers = new List<string>();
            pers.Add(AppState.Descargas);
            foreach (Environment.SpecialFolder sf in new[]
            {
                Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments,
                Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyVideos
            })
            {
                string r = Environment.GetFolderPath(sf);
                if (!string.IsNullOrEmpty(r)) pers.Add(r);
            }

            List<Elem> l = new List<Elem>();
            foreach (Carpeta c in AppState.Analisis.Vacias(20000))
            {
                string rv = c.Ruta;
                bool mia = false;
                foreach (string p in pers) if (Proteccion.Dentro(rv, p)) { mia = true; break; }
                l.Add(new Elem
                {
                    Nombre = rv,
                    Bytes = 0,
                    Info = mia ? "" : "quizá de un programa",
                    Ruta = rv,
                    Riesgo = c.Riesgo,
                    Auto = mia,
                    Dato = c,
                    Dir = true
                });
            }
            l.Sort(delegate(Elem a, Elem b) { return b.Auto.CompareTo(a.Auto); });
            if (l.Count > 2000) l.RemoveRange(2000, l.Count - 2000);
            Actions.ShowYEliminar("Carpetas vacías", "No contienen ningún archivo (ni en sus subcarpetas). No liberan espacio, solo ordenan.", l, true);
        }

        public static void ShowDuplicados()
        {
            if (!Actions.ConfirmAnalisis()) return;
            long[] mins = new[] { 1024L * 1024L, 10L * 1024L * 1024L, 100L * 1024L * 1024L };
            int i = Tui.ShowMenu("Archivos duplicados", "Se comparan por contenido (SHA-256). Tamaño mínimo:",
                new[] { "1 MB", "10 MB (más rápido)", "100 MB (muy rápido)" });
            if (i < 0) return;

            Duplicados d = new Duplicados();
            Tui.ShowTitulo("Buscando duplicados", "Solo lectura. Pulsa Esc para cancelar.");
            int y = Console.CursorTop;
            d.Iniciar(AppState.Analisis.Candidatos(mins[i]));

            while (!d.Fin)
            {
                double f = d.Total > 0 ? (double)d.Hechos / d.Total : 0.0;
                Tui.WriteFila(y, string.Format("  {0} {1:P0}   {2} de {3}", Tui.GetBarra(f, 30), f, Tui.FormatTam(d.Hechos), Tui.FormatTam(d.Total)), ConsoleColor.White);
                Tui.WriteFila(y + 1, "  " + Tui.FormatCorto(d.Actual, Console.WindowWidth - 4), ConsoleColor.DarkGray);
                Thread.Sleep(120);
                if (Tui.TestTecla() && Tui.ReadTecla().Key == ConsoleKey.Escape) d.Cancelar = true;
            }
            if (d.Cancelar) return;
            if (!string.IsNullOrEmpty(d.Falla))
            {
                Tui.WriteColored("  Error: " + d.Falla, ConsoleColor.Red);
                Tui.WaitTecla();
                return;
            }

            List<Elem> its = new List<Elem>();
            int n = 0;
            long rec = 0;
            foreach (List<Archivo> g in d.Grupos)
            {
                n++;
                bool primero = true;
                foreach (Archivo x in g)
                {
                    Elem it = Tui.ConvertToElemArchivo(x);
                    it.Grupo = n;
                    it.Auto = !primero;
                    if (primero) it.Info = "más antiguo  " + it.Info;
                    else { rec += x.Bytes; it.Info = "copia        " + it.Info; }
                    its.Add(it);
                    primero = false;
                }
                if (its.Count >= 3000) break;
            }

            Actions.ShowYEliminar("Archivos duplicados",
                string.Format("{0} grupos, hasta {1} recuperables. A = marcar todas las copias menos la más antigua.", n, Tui.FormatTam(rec)),
                its, false, ProtectDuplicados);
        }

        private static void ProtectDuplicados(List<Elem> l)
        {
            Tui.ShowTitulo("Verificando copias...", "Se comprueba de nuevo el contenido antes de borrar.");
            int cambios = 0;
            Dictionary<int, List<Elem>> grupos = new Dictionary<int, List<Elem>>();
            foreach (Elem x in l)
            {
                if (x.Grupo == 0) continue;
                List<Elem> gl;
                if (!grupos.TryGetValue(x.Grupo, out gl)) { gl = new List<Elem>(); grupos[x.Grupo] = gl; }
                gl.Add(x);
            }

            foreach (KeyValuePair<int, List<Elem>> kv in grupos)
            {
                List<Elem> mk = new List<Elem>();
                List<Elem> noMk = new List<Elem>();
                foreach (Elem x in kv.Value) { if (x.Marcado) mk.Add(x); else noMk.Add(x); }
                if (mk.Count == 0) continue;

                string huella = null;
                string deMarcado = Duplicados.HuellaCompleta(mk[0].Ruta);
                foreach (Elem q in noMk)
                {
                    string hq = Duplicados.HuellaCompleta(q.Ruta);
                    if (!string.IsNullOrEmpty(hq) && hq == deMarcado) { huella = hq; break; }
                }

                if (string.IsNullOrEmpty(huella))
                {
                    mk[0].Marcado = false;
                    cambios++;
                    huella = deMarcado;
                    Tui.WriteColored(string.Format("  Se conserva 1 copia del grupo #{0}: {1}", kv.Key, mk[0].Ruta), ConsoleColor.Yellow);
                }

                foreach (Elem m in mk)
                {
                    if (!m.Marcado) continue;
                    if (string.IsNullOrEmpty(huella) || Duplicados.HuellaCompleta(m.Ruta) != huella)
                    {
                        m.Marcado = false;
                        cambios++;
                        Tui.WriteColored("  Se desmarca (ya no es idéntico): " + m.Ruta, ConsoleColor.Yellow);
                    }
                }
            }
            if (cambios > 0) Tui.WaitTecla();
        }

        public static void ShowBasura()
        {
            while (true)
            {
                Tui.ShowTitulo("Buscando archivos basura...", "Solo lectura, espera un momento.");
                List<Elem> its = Actions.GetElemBasura();
                its.Sort(delegate(Elem a, Elem b) { return b.Bytes.CompareTo(a.Bytes); });
                string sub = string.Format("Encontrado: {0}.{1}", Tui.FormatTam(Tui.GetSuma(its)),
                    AppState.Admin ? "" : " Como administrador aparecen también las áreas del sistema.");

                while (true)
                {
                    ResultadoLista r = Tui.ShowLista("Archivos basura (borrado definitivo)", sub, its);
                    if (r.Accion != AccionLista.Eliminar) return;
                    List<Elem> marcados = new List<Elem>();
                    foreach (Elem x in its) if (x.Marcado) marcados.Add(x);
                    if (Actions.InvokeBasura(marcados)) break;
                }
            }
        }

        public static void ShowAutomatica()
        {
            Tui.ShowTitulo("Limpieza automática", "Buscando basura segura... (solo lectura)");
            List<GrupoAuto> grupos = Actions.GetGruposAuto(Actions.GetElemBasura());
            List<Elem> elems = new List<Elem>();
            HashSet<string> abiertosSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (GrupoAuto g in grupos)
            {
                elems.AddRange(g.Elems);
                foreach (string ab in g.Abiertos) abiertosSet.Add(ab);
            }
            elems.Sort(delegate(Elem a, Elem b) { return b.Bytes.CompareTo(a.Bytes); });
            List<string> abiertos = new List<string>(abiertosSet);

            while (true)
            {
                Tui.ShowTitulo("Limpieza automática", "Borra definitivamente solo basura que se puede eliminar sin preocuparse.");
                int an = Console.WindowWidth - 16;
                foreach (GrupoAuto g in grupos)
                {
                    if (g.Elems.Count == 0) continue;
                    Tui.WriteColored(string.Format("  {0,10}  {1}", Tui.FormatTam(g.Bytes), g.Nombre), ConsoleColor.White);
                    Tui.WriteColored("              " + Tui.FormatCorto(g.Texto, an), ConsoleColor.DarkGray);
                }
                if (abiertos.Count > 0)
                {
                    Console.WriteLine();
                    Tui.WriteColored("  Se omite por estar abierto: " + string.Join(", ", abiertos.ToArray()) + ". Ciérralo si quieres limpiarlo también.", ConsoleColor.Yellow);
                }
                if (elems.Count == 0)
                {
                    Tui.WriteColored("  No hay basura que limpiar ahora mismo.", ConsoleColor.Green);
                    Tui.WaitTecla();
                    return;
                }

                Console.WriteLine();
                Tui.WriteColored("  NO se toca: tus archivos, Descargas, Papelera, programas, caché gráfica ni Windows Update.", ConsoleColor.Cyan);
                if (!AppState.Admin) Tui.WriteColored("  Como administrador también se limpian las áreas del sistema.", ConsoleColor.DarkGray);
                Console.WriteLine();
                Tui.WriteColored(string.Format("  Se liberarán unos {0}. ¿Estás dispuesto a eliminarlo? [S] Sí  [N] No  [V] Ver carpetas ",
                    Tui.FormatTam(Tui.GetSuma(elems))), ConsoleColor.Yellow, ConsoleColor.Black, false);

                ConsoleKey k = default(ConsoleKey);
                while (k != ConsoleKey.S && k != ConsoleKey.N && k != ConsoleKey.V && k != ConsoleKey.Escape)
                {
                    k = Tui.ReadTecla().Key;
                }
                if (k == ConsoleKey.V)
                {
                    Tui.ShowLista("Carpetas que se limpiarán", "Se borra su contenido, no la carpeta.", elems, false, false, true);
                    continue;
                }
                if (k != ConsoleKey.S)
                {
                    Console.WriteLine("No");
                    Console.WriteLine();
                    Tui.WriteColored("  Cancelado, no se tocó nada.", ConsoleColor.DarkGray);
                    Tui.WaitTecla();
                    return;
                }
                Tui.ShowTitulo("Limpiando...");
                Actions.ClearBasura(elems);
                return;
            }
        }

        private static Dictionary<string, List<Elem>> GetInfoDescargas(Analisis an)
        {
            Regex reInst = new Regex(@"\.(exe|msi|msix|msixbundle|appx|appxbundle|iso)$", RegexOptions.IgnoreCase);
            Regex reComp = new Regex(@"\.(zip|rar|7z|tar|gz|tgz|xz)$", RegexOptions.IgnoreCase);
            Regex reParc = new Regex(@"\.(crdownload|part|partial|opdownload|download)$", RegexOptions.IgnoreCase);
            Regex reRep = new Regex(@"^(.+?) ?\(\d+\)(\.[^.]+)?$");

            List<Elem> l = new List<Elem>();
            foreach (Carpeta h in an.Raiz.Hijas)
            {
                DateTime f = DateTime.MinValue;
                try { f = Directory.GetLastWriteTime(h.Ruta); } catch { }
                l.Add(new Elem
                {
                    Nombre = h.Nombre + "\\",
                    Bytes = h.Total,
                    Info = f.ToString("yyyy-MM-dd"),
                    Ruta = h.Ruta,
                    Riesgo = h.Riesgo,
                    Dato = h,
                    Dir = true,
                    Fecha = f
                });
            }
            foreach (Archivo x in an.Raiz.Archivos)
            {
                if (string.Equals(x.Nombre, "desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                DateTime f = x.Fecha;
                try { DateTime c = File.GetCreationTime(x.Ruta); if (c > f) f = c; } catch { }
                l.Add(new Elem
                {
                    Nombre = x.Nombre,
                    Bytes = x.Bytes,
                    Info = f.ToString("yyyy-MM-dd"),
                    Ruta = x.Ruta,
                    Riesgo = x.Riesgo,
                    Dato = x,
                    Fecha = f
                });
            }
            l.Sort(delegate(Elem a, Elem b) { return b.Bytes.CompareTo(a.Bytes); });

            DateTime hoy = DateTime.Now;
            HashSet<string> dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> noms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<Elem> arch = new List<Elem>();
            foreach (Elem x in l)
            {
                string nm = x.Nombre.TrimEnd('\\');
                noms.Add(nm);
                if (x.Dir) dirs.Add(nm);
                else arch.Add(x);
            }

            var res = new Dictionary<string, List<Elem>>();
            res["Todo"] = l;
            res["Instaladores e ISO"] = arch.FindAll(delegate(Elem x) { return reInst.IsMatch(x.Nombre); });
            res["Comprimidos"] = arch.FindAll(delegate(Elem x) { return reComp.IsMatch(x.Nombre); });
            res["Comprimidos con carpeta del mismo nombre"] = arch.FindAll(delegate(Elem x)
            {
                return reComp.IsMatch(x.Nombre) && dirs.Contains(Path.GetFileNameWithoutExtension(x.Nombre));
            });
            res["Descargas incompletas (más de 1 día)"] = arch.FindAll(delegate(Elem x)
            {
                return reParc.IsMatch(x.Nombre) && x.Fecha < hoy.AddDays(-1);
            });
            res["Nombre repetido, tipo \"archivo (1)\""] = arch.FindAll(delegate(Elem x)
            {
                Match m = reRep.Match(x.Nombre);
                return m.Success && noms.Contains(m.Groups[1].Value + m.Groups[2].Value);
            });
            res["Con más de 3 meses"] = l.FindAll(delegate(Elem x) { return x.Fecha < hoy.AddMonths(-3); });
            res["Con más de 1 año"] = l.FindAll(delegate(Elem x) { return x.Fecha < hoy.AddYears(-1); });
            res["Más de 100 MB"] = l.FindAll(delegate(Elem x) { return x.Bytes >= 100L * 1024L * 1024L; });
            return res;
        }

        public static void ShowDescargas()
        {
            string real = Directory.Exists(AppState.Descargas) ? Ops.RutaReal(AppState.Descargas) : null;
            if (string.IsNullOrEmpty(real))
            {
                Tui.ShowTitulo("Descargas");
                Console.WriteLine("  No se puede abrir " + AppState.Descargas);
                Tui.WaitTecla();
                return;
            }
            Analisis an = Actions.StartAnalisis(real, "Analizando Descargas:");
            if (an == null) return;

            int pos = 0;
            while (true)
            {
                Dictionary<string, List<Elem>> g = GetInfoDescargas(an);
                long tot = Math.Max(1L, an.Raiz.Total);
                List<string> claves = new List<string>(g.Keys);
                List<Elem> its = new List<Elem>();
                foreach (string k in claves)
                {
                    long s = Tui.GetSuma(g[k]);
                    double frac = (double)s / tot;
                    its.Add(new Elem
                    {
                        Nombre = k,
                        Bytes = s,
                        Info = string.Format("{0} {1,5:P0} {2,6:N0} elem.", Tui.GetBarra(frac, 20), frac, g[k].Count)
                    });
                }
                its.Add(new Elem { Nombre = "Por tipo de archivo (incluye subcarpetas)", Bytes = -1 });
                its.Add(new Elem { Nombre = "Exportar este reporte a HTML", Bytes = -1 });

                ResultadoLista r = Tui.ShowLista("Reporte de Descargas",
                    string.Format("{0}   {1} en {2} archivos", real, Tui.FormatTam(an.Raiz.Total), an.Raiz.Cuenta),
                    its, true, false, false, pos);
                if (r.Accion == AccionLista.Esc) return;
                pos = r.Indice;
                if (pos < claves.Count)
                {
                    Actions.ShowYEliminar("Descargas: " + claves[pos], "Lo que elimines va a la Papelera.", g[claves[pos]], false, null, an);
                }
                else if (pos == claves.Count)
                {
                    List<Elem> t = new List<Elem>();
                    foreach (Grupo gr in an.PorTipo())
                    {
                        double frac = (double)gr.Bytes / tot;
                        t.Add(new Elem
                        {
                            Nombre = gr.Nombre,
                            Bytes = gr.Bytes,
                            Info = string.Format("{0} {1,5:P0} {2,8:N0} arch.", Tui.GetBarra(frac, 20), frac, gr.Cuenta)
                        });
                    }
                    Tui.ShowLista("Descargas por tipo", real, t, false, false, true);
                }
                else
                {
                    ShowGuardado(ExportDescargas(an, g, real));
                }
            }
        }

        private static string ConvertToH(string t) { return WebUtility.HtmlEncode(t ?? ""); }

        private static string GetTablaHtml(string titulo, string[] cab, List<string[]> filas)
        {
            StringBuilder s = new StringBuilder();
            s.Append("<h2>").Append(ConvertToH(titulo)).Append("</h2>");
            if (filas == null || filas.Count == 0) return s.Append("<p class=\"g\">Sin elementos.</p>").ToString();
            s.Append("<div class=\"t\"><table><tr>");
            foreach (string c in cab) s.Append("<th>").Append(ConvertToH(c)).Append("</th>");
            s.Append("</tr>");
            foreach (string[] f in filas)
            {
                s.Append("<tr>");
                foreach (string cell in f) s.Append("<td>").Append(ConvertToH(cell)).Append("</td>");
                s.Append("</tr>");
            }
            s.Append("</table></div>");
            return s.ToString();
        }

        private static string SaveHtml(string nombre, string titulo, string cuerpo)
        {
            string f = Path.Combine(Tui.GetDirReportes(), string.Format("{0}_{1}.html", nombre, DateTime.Now.ToString("yyyyMMdd_HHmmss")));
            string css = ":root{color-scheme:light dark}body{font:15px/1.5 Segoe UI,sans-serif;max-width:1100px;margin:2rem auto;padding:0 1rem;background:#fff;color:#1b1f24}h1{margin-bottom:0}h2{margin-top:2rem;font-size:1.1rem}.g{color:#6b7280}.t{overflow-x:auto}table{border-collapse:collapse;width:100%}th,td{text-align:left;padding:.35rem .6rem;border-bottom:1px solid #8884}td:first-child{white-space:nowrap;font-variant-numeric:tabular-nums}td:last-child{word-break:break-all}@media(prefers-color-scheme:dark){body{background:#14171c;color:#e5e7eb}}";
            string h = string.Format("<!doctype html><html lang=\"es\"><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\"><title>{0}</title><style>{1}</style><h1>{0}</h1><p class=\"g\">{2}</p>{3}</html>",
                ConvertToH(titulo), css, DateTime.Now.ToString("yyyy-MM-dd HH:mm"), cuerpo);
            File.WriteAllText(f, h, new UTF8Encoding(false));
            return f;
        }

        public static void ShowGuardado(string f)
        {
            if (string.IsNullOrEmpty(f)) return;
            Tui.ShowTitulo("Reporte guardado");
            Tui.WriteColored("  " + f, ConsoleColor.Green);
            if (Tui.ReadSiNo("¿Abrirlo ahora?"))
            {
                try { Process.Start(new ProcessStartInfo(f) { UseShellExecute = true }); } catch { }
            }
        }

        private static string ExportDescargas(Analisis an, Dictionary<string, List<Elem>> g, string r)
        {
            StringBuilder c = new StringBuilder();
            List<string[]> resFilas = new List<string[]>();
            foreach (string k in g.Keys) resFilas.Add(new[] { Tui.FormatTam(Tui.GetSuma(g[k])), g[k].Count.ToString(), k });
            c.Append(GetTablaHtml("Resumen", new[] { "Tamaño", "Elementos", "Grupo" }, resFilas));

            List<string[]> tipoFilas = new List<string[]>();
            foreach (Grupo t in an.PorTipo()) tipoFilas.Add(new[] { Tui.FormatTam(t.Bytes), t.Cuenta.ToString(), t.Nombre });
            c.Append(GetTablaHtml("Por tipo", new[] { "Tamaño", "Archivos", "Tipo" }, tipoFilas));

            foreach (string k in g.Keys)
            {
                List<string[]> f = new List<string[]>();
                int lim = Math.Min(100, g[k].Count);
                for (int i = 0; i < lim; i++) f.Add(new[] { Tui.FormatTam(g[k][i].Bytes), g[k][i].Info, g[k][i].Ruta });
                c.Append(GetTablaHtml(k + " (hasta 100)", new[] { "Tamaño", "Fecha", "Ruta" }, f));
            }
            return SaveHtml("descargas", "Reporte de Descargas: " + r, c.ToString());
        }

        public static string ExportReporte()
        {
            if (!Actions.ConfirmAnalisis()) return null;
            Analisis an = AppState.Analisis;
            StringBuilder c = new StringBuilder();

            List<string[]> dFilas = new List<string[]>();
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                if (!d.IsReady) continue;
                double usado = d.TotalSize > 0 ? 1.0 - (double)d.TotalFreeSpace / d.TotalSize : 0.0;
                dFilas.Add(new[] { d.Name, Tui.FormatTam(d.TotalSize), Tui.FormatTam(d.TotalFreeSpace), string.Format("{0:P0}", usado) });
            }
            c.Append(GetTablaHtml("Discos", new[] { "Unidad", "Total", "Libre", "Usado" }, dFilas));

            List<Carpeta> hijas = new List<Carpeta>(an.Raiz.Hijas);
            hijas.Sort(delegate(Carpeta a, Carpeta b) { return b.Total.CompareTo(a.Total); });
            List<string[]> hFilas = new List<string[]>();
            foreach (Carpeta x in hijas) hFilas.Add(new[] { Tui.FormatTam(x.Total), x.Cuenta.ToString(), x.Ruta });
            c.Append(GetTablaHtml("Carpetas del primer nivel", new[] { "Tamaño", "Archivos", "Carpeta" }, hFilas));

            List<string[]> cgFilas = new List<string[]>();
            foreach (Carpeta x in an.CarpetasGrandes(50)) cgFilas.Add(new[] { Tui.FormatTam(x.Total), x.Cuenta.ToString(), x.Ruta });
            c.Append(GetTablaHtml("Las 50 carpetas más grandes", new[] { "Tamaño", "Archivos", "Carpeta" }, cgFilas));

            List<string[]> arFilas = new List<string[]>();
            foreach (Archivo x in an.Buscar(100, 0, "", 0, false)) arFilas.Add(new[] { Tui.FormatTam(x.Bytes), x.Fecha.ToString("yyyy-MM-dd"), x.Ruta });
            c.Append(GetTablaHtml("Los 100 archivos más grandes", new[] { "Tamaño", "Modificado", "Archivo" }, arFilas));

            List<string[]> tpFilas = new List<string[]>();
            foreach (Grupo x in an.PorTipo()) tpFilas.Add(new[] { Tui.FormatTam(x.Bytes), x.Cuenta.ToString(), x.Nombre });
            c.Append(GetTablaHtml("Por tipo de archivo", new[] { "Tamaño", "Archivos", "Tipo" }, tpFilas));

            if (an.SinAcceso > 0) c.Append(string.Format("<p class=\"g\">{0} carpetas no se pudieron leer por permisos.</p>", an.SinAcceso));
            return SaveHtml("disco", "Auditoría de " + AppState.Objetivo, c.ToString());
        }

        public static void ShowConsejos()
        {
            Tui.ShowTitulo("Consejos y estado del disco", "Solo informa, no cambia nada.");
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",
                    "SELECT FriendlyName, MediaType, Size, HealthStatus FROM MSFT_PhysicalDisk"))
                {
                    foreach (ManagementObject d in s.Get())
                    {
                        string name = Convert.ToString(d["FriendlyName"]);
                        string media = MediaTypeName(d["MediaType"]);
                        double size = d["Size"] != null ? Convert.ToDouble(d["Size"]) : 0;
                        string health = HealthStatusName(d["HealthStatus"]);
                        Tui.WriteColored(string.Format("  Disco: {0}  {1}  {2}  Salud: {3}", name, media, Tui.FormatTam(size), health),
                            health == "Healthy" ? ConsoleColor.Green : ConsoleColor.Red);
                    }
                }
            }
            catch
            {
                Tui.WriteColored("  No se pudo leer la salud del disco.", ConsoleColor.DarkGray);
            }

            Console.WriteLine();
            string u = AppState.Win.Substring(0, 3);
            string[][] sysFiles = new[]
            {
                new[] { "hiberfil.sys", "Hibernación. Se quita (como administrador) con: powercfg /h off. Pierdes hibernar e inicio rápido." },
                new[] { "pagefile.sys", "Memoria virtual. Windows la administra; conviene no tocarla." },
                new[] { "swapfile.sys", "Memoria virtual de apps. No tocar." }
            };
            foreach (string[] q in sysFiles)
            {
                try
                {
                    string[] f = Directory.GetFiles(u, q[0]);
                    if (f.Length > 0)
                    {
                        long len = new FileInfo(f[0]).Length;
                        Tui.WriteColored(string.Format("  {0,10}  {1}{2}", Tui.FormatTam(len), u, q[0]), ConsoleColor.White);
                        Tui.WriteColored("              " + q[1], ConsoleColor.DarkGray);
                    }
                }
                catch { }
            }

            if (Directory.Exists(u + "Windows.old"))
            {
                Tui.WriteColored("  " + u + "Windows.old", ConsoleColor.White);
                Tui.WriteColored("              Instalación anterior. Quítala en Configuración > Sistema > Almacenamiento > Archivos temporales.", ConsoleColor.DarkGray);
            }

            if (AppState.Admin)
            {
                try
                {
                    using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT AllocatedSpace FROM Win32_ShadowStorage"))
                    {
                        foreach (ManagementObject sh in s.Get())
                        {
                            double alloc = sh["AllocatedSpace"] != null ? Convert.ToDouble(sh["AllocatedSpace"]) : 0;
                            Tui.WriteColored(string.Format("  {0,10}  Puntos de restauración", Tui.FormatTam(alloc)), ConsoleColor.White);
                            Tui.WriteColored("              Se ajustan en Propiedades del sistema > Protección del sistema.", ConsoleColor.DarkGray);
                        }
                    }
                }
                catch { }
            }

            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                if (d.IsReady && d.DriveType == DriveType.Fixed && d.TotalSize > 0 && (double)d.TotalFreeSpace / d.TotalSize < 0.1)
                {
                    Console.WriteLine();
                    Tui.WriteColored("  " + d.Name + " tiene menos del 10 % libre.", ConsoleColor.Red);
                }
            }
            Tui.WaitTecla();
        }

        private static string MediaTypeName(object val)
        {
            if (val == null) return "Unspecified";
            int code;
            if (!int.TryParse(val.ToString(), out code)) return val.ToString();
            switch (code)
            {
                case 3: return "HDD";
                case 4: return "SSD";
                case 5: return "SCM";
                default: return "Unspecified";
            }
        }

        private static string HealthStatusName(object val)
        {
            if (val == null) return "Unknown";
            int code;
            if (!int.TryParse(val.ToString(), out code)) return val.ToString();
            switch (code)
            {
                case 0: return "Healthy";
                case 1: return "Warning";
                case 2: return "Unhealthy";
                default: return "Unknown";
            }
        }

        public static void ShowHistorial()
        {
            string f = Path.Combine(Tui.GetDirReportes(), "historial.csv");
            if (!File.Exists(f))
            {
                Tui.ShowTitulo("Historial");
                Console.WriteLine("  Aún no has eliminado nada.");
                Tui.WaitTecla();
                return;
            }

            List<string[]> rows = ReadCsv(f);
            int start = Math.Max(0, rows.Count - 500);
            List<Elem> its = new List<Elem>();
            for (int i = rows.Count - 1; i >= start; i--)
            {
                string[] r = rows[i];
                if (r.Length < 5) continue;
                long b = 0;
                long.TryParse(r[3], out b);
                its.Add(new Elem
                {
                    Nombre = string.Format("{0}  {1,-20} {2}", r[0], r[1], r[2]),
                    Bytes = b,
                    Info = r[4],
                    Ruta = r[2]
                });
            }
            Tui.ShowLista("Historial de eliminaciones", f, its, false, false, true);
        }

        private static List<string[]> ReadCsv(string path)
        {
            List<string[]> res = new List<string[]>();
            try
            {
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                for (int i = 1; i < lines.Length; i++)
                {
                    if (string.IsNullOrEmpty(lines[i])) continue;
                    res.Add(ParseCsvLine(lines[i]));
                }
            }
            catch { }
            return res;
        }

        private static string[] ParseCsvLine(string line)
        {
            List<string> cols = new List<string>();
            StringBuilder sb = new StringBuilder();
            bool inQuotes = false;
            for (int i = 0; i < line.Length; i++)
            {
                char ch = line[i];
                if (inQuotes)
                {
                    if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                    else if (ch == '"') inQuotes = false;
                    else sb.Append(ch);
                }
                else
                {
                    if (ch == '"') inQuotes = true;
                    else if (ch == ',') { cols.Add(sb.ToString()); sb.Clear(); }
                    else sb.Append(ch);
                }
            }
            cols.Add(sb.ToString());
            return cols.ToArray();
        }

        public static bool RestartAdmin()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(AppState.ExePath)
                {
                    Verb = "runas",
                    UseShellExecute = true
                };
                if (!string.IsNullOrEmpty(AppState.Objetivo))
                {
                    string obj = AppState.Objetivo.EndsWith("\\") ? AppState.Objetivo + "\\" : AppState.Objetivo;
                    psi.Arguments = "-Ruta \"" + obj + "\"";
                }
                Process.Start(psi);
                return true;
            }
            catch
            {
                Tui.ShowTitulo("Administrador");
                Tui.WriteColored("  No se concedió el permiso; se continúa sin administrador.", ConsoleColor.Yellow);
                Tui.WaitTecla();
                return false;
            }
        }
    }
}
