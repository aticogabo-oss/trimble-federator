# Trimble Federation Gabotoxic

![Trimble Federation Gabotoxic](./assets/banner.jpg)

> **Extensión personalizada para Trimble Connect Web + Agente Local de Windows (.NET)** para descargar modelos de forma limpia (**sin archivos duplicados** ni *Trimble Connect Sync*) y generar automáticamente el **modelo federado en Autodesk Navisworks (2024, 2025, 2026, 2027+)**.

---

## Características principales

- **Sin Trimble Connect Sync y cero duplicados:** descarga estrictamente unidireccional vía **Trimble Connect Core REST API**, validando `versionId` y `md5` para bajar únicamente archivos nuevos o modificados.
- **Compatible con cualquier versión de Navisworks (2024–2027+):** detecta automáticamente todas las instalaciones de **Navisworks Manage / Simulate** en Windows y ejecuta `FiletoolsTaskRunner.exe`.
- **Funciona con rol de Administrador de Proyecto:** no requiere ser Administrador de Cuenta ni solicitar llaves de desarrollador (usa la sesión activa del navegador mediante *Trimble Connect Workspace API*).
- **100 % gratuito y privado:** cada usuario utiliza su propia sesión y permisos de Trimble Connect; todo el procesamiento ocurre localmente en su PC.
- **Progreso en vivo, cancelación y Modo Rápido (`v1.1.0`):**
  - Barra de progreso y registro de actividad en tiempo real.
  - Botón **Cancelar Proceso** para detener la descarga o Navisworks al instante.
  - **Modo rápido:** omite automáticamente archivos `.rvt` / `.dwg` pesados si ya existe su versión ligera (`.nwc` / `.ifc`) en la misma carpeta.
  - Soporte para salida en **`.nwd`** (compartible) o **`.nwf`** (ultra rápido para coordinación diaria).

---

## Requisitos del usuario

| Requisito | Detalle |
| --- | --- |
| **Sistema operativo** | Windows 10 u 11 (64 bits) |
| **Trimble Connect** | Cuenta con acceso al proyecto (rol *Project Admin* para instalar la extensión una sola vez; cualquier miembro del proyecto puede usarla después) |
| **Autodesk Navisworks** | Navisworks Manage o Simulate 2024, 2025, 2026, 2027 o superior *(opcional si solo deseas descargar archivos sin federar)* |
| **Runtime (.NET)** | [.NET Runtime / SDK](https://dotnet.microsoft.com/download) si ejecutas la `.dll`, o **ninguno** si usas el `.exe` autocontenido |

---

## Instalación rápida (para cualquier proyecto o equipo)

> Consulta también la guía completa paso a paso en [GUIA_INSTALACION_Y_USO.md](./GUIA_INSTALACION_Y_USO.md).

### Paso 1 — Instalar la extensión en Trimble Connect Web (1 sola vez por proyecto)
1. Abre tu proyecto en **Trimble Connect Web** (`https://web.connect.trimble.com`).
2. En la barra azul izquierda entra a **Settings (engranaje) → Apps & Capabilities**.
3. Haz clic en **+ Add Custom**.
4. Selecciona **Manifest URL** y pega:
   ```
   https://aticogabo-oss.github.io/trimble-federator/manifest.json
   ```
5. Pulsa **Add** y activa el interruptor azul de **Trimble Federation Gabotoxic**.
6. Recarga la página (`Ctrl + F5`). Verás el nuevo ícono azul con capas blancas en la barra izquierda de tu proyecto.

### Paso 2 — Iniciar el Agente Local en Windows
Clona o descarga este repositorio y ejecuta en PowerShell:

```powershell
git clone https://github.com/aticogabo-oss/trimble-federator.git
cd trimble-federator\agent
dotnet run
```

O compila un ejecutable portátil `.exe` para compartir con tu equipo (sin requerir .NET instalado en otras PCs):

```powershell
cd trimble-federator\agent
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
```

El agente quedará escuchando en `http://localhost:5179`.

### Paso 3 — Descargar y Federar tu proyecto
1. En **Trimble Connect Web**, haz clic en el ícono de **Trimble Federation Gabotoxic** en la barra izquierda y pulsa **Allow** cuando te solicite permiso de sesión.
2. Pulsa el botón azul **Abrir Consola Local en mi PC (Recomendado)** (esto evita bloqueos de red local en Edge/Chrome).
3. En la pestaña local (`http://localhost:5179`) verás ambos indicadores en verde (**Trimble: Sesión recibida** y **Agente PC: Conectado**) junto con tu versión de Navisworks detectada.
4. Selecciona las carpetas/disciplinas, formatos (`.nwc`, `.nwd`, `.ifc`, `.rvt`, `.dwg`), carpeta destino y formato de salida (`.nwd` o `.nwf`).
5. Pulsa **Descargar Limpio y Federar en Navisworks**.

---

## Consejos para federar 10× más rápido
- **Usa `.nwf` para coordinación diaria:** enlaza los modelos locales en segundos sin recomprimir gigabytes cada vez. Usa `.nwd` cuando necesites entregar un archivo único compartible.
- **Deja activado el Modo Rápido:** evita convertir `.rvt` / `.dwg` si la misma carpeta ya contiene `.nwc` o `.ifc`.
- **Descarga incremental automática:** la primera corrida baja todos los modelos y guarda `.trimble_federator_state.json`; las siguientes corridas omiten en segundos todo lo que no cambió en la nube.

---

## Estructura del repositorio

```text
trimble-federator/
├── web/                              # Extensión web (GitHub Pages)
│   ├── manifest.json                 # Capability Manifest para Trimble Connect
│   ├── index.html                    # Interfaz de usuario (Trimble Connect + consola local)
│   ├── app.js                        # Lógica WorkspaceAPI + monitoreo en vivo del agente
│   └── icon.svg                      # Ícono oficial de la extensión
├── agent/                            # Agente Local de Windows en C# (.NET)
│   ├── Program.cs                    # API local (localhost:5179) con jobs async y cancelación
│   ├── Models/ApiModels.cs           # Modelos de datos y estado de progreso
│   └── Services/
│       ├── TrimbleApiService.cs      # Cliente REST multi-región + control versionId/md5
│       ├── NavisworksService.cs      # Autodetección 2024-2027+ y FiletoolsTaskRunner.exe
│       └── JobManager.cs             # Gestión de trabajos en segundo plano y cancelación
├── .github/workflows/pages.yml       # Despliegue automático a GitHub Pages
├── set-github-url.ps1                # Script para personalizar el manifest con tu usuario GitHub
├── GUIA_INSTALACION_Y_USO.md         # Instructivo detallado para usuarios finales
└── README.md
```

---

## Hoja de ruta (próximas integraciones)
- [x] Descarga unidireccional limpia sin duplicados (Trimble Connect REST API)
- [x] Federación automática multi-versión en **Navisworks Manage / Simulate (2024–2027+)**
- [x] Progreso en vivo, cancelación y filtro inteligente de versiones ligeras
- [ ] Add-in de federación automática para **Autodesk Revit**
- [ ] Plugin de federación por Xrefs para **AutoCAD Plant 3D**

---

Desarrollado por **Gabotoxic** (`aticogabo-oss`). Si te resulta útil, deja una estrella en el repositorio.
