# Auditor de Disco

Herramienta interactiva de consola para Windows que analiza el uso de espacio en disco y te permite limpiar de forma segura solo lo que marques y confirmes.

## Características principales

- **Análisis rápido con motor nativo C# (Win32 API)**: escaneo en segundo plano con `FindFirstFileExW`, soporte de rutas largas (`\\?\`) y detección de archivos *solo en la nube* (OneDrive) sin descargarlos.
- **Protección de sistema**: bloquea rutas críticas de Windows, perfiles ajenos y archivos esenciales para evitar borrados accidentales.
- **Vistas de espacio**:
  - Explorador de carpetas por tamaño
  - Archivos más pesados y distribución por tipos
  - Archivos antiguos y carpetas vacías
  - Detección de **duplicados** por tamaño y hash SHA-256
  - Reporte específico de **Descargas**
- **Limpieza segura**:
  - Archivos personales enviados a la **Papelera de reciclaje**
  - Archivos basura (temporales y cachés de navegadores/apps) con borrado definitivo controlado
  - Limpieza automática guiada sobre lista blanca
- **Reportes y trazabilidad**: exportación a HTML y registro de cada eliminación en `Reportes/historial.csv`.

## Requisitos

- Windows 10 / 11
- PowerShell 5.1 (incluido en Windows)
- Para compilar el `.exe`: .NET Framework 4.x (`csc.exe`, incluido en Windows)

## Uso

### Opción 1: Ejecutable independiente (`.exe`)
Descarga `Auditor-Disco.exe` desde **Releases** (o compílalo localmente) y haz doble clic, o ejecútalo desde consola:

```powershell
.\Auditor-Disco.exe
.\Auditor-Disco.exe -Ruta D:\
```

### Opción 2: Desde el código fuente
Haz doble clic en `Auditor-Disco.bat` o ejecuta:

```powershell
powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File .\AuditorDisco.ps1
```

## Compilar el `.exe`

El script `Compilar-Exe.ps1` embebe `AuditorDisco.ps1` dentro de `Auditor-Disco.exe` usando `build/Launcher.cs` y `csc.exe`:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Compilar-Exe.ps1
```

## Estructura del repositorio

```text
├── AuditorDisco.ps1          # Script principal + motor C# embebido
├── Auditor-Disco.bat         # Lanzador directo en consola
├── Compilar-Exe.ps1          # Compilador del ejecutable independiente
├── Guia-Auditor-Disco.pdf    # Guía de uso
└── build/
    └── Launcher.cs           # Lanzador C# que embebe el .ps1
```

## Licencia

Distribuido bajo licencia [MIT](LICENSE).
