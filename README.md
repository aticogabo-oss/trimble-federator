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
- **Árbol de carpetas desplegable (`v1.2.0`):** cada carpeta se abre y muestra sus archivos con casilla propia. Puedes desmarcar archivos sueltos (por ejemplo, un DWG de `10. Tuberías`) sin apagar todo el formato. La selección se guarda por proyecto y hay buscador por nombre.
- **Salidas para AutoCAD (`v1.2.0`):**
  - **DWG 3D con 3D Solid:** cada objeto del federado se convierte en `3DSOLID`. No quedan mallas, polyface ni polymesh; lo que no cierra como sólido se descarta y se informa en el registro.
  - **Flatshot:** vistas 2D proyectadas (planta, 4 elevaciones y 4 isométricas) con líneas ocultas removidas y, si quieres, dibujadas en capa `OCULTO`.
  - **Planta 2D:** solo la vista de planta, en coordenadas reales.
  - Capas por archivo de origen (disciplina). Sin AutoCAD instalado se entregan DXF.

---

## Requisitos del usuario

| Requisito | Detalle |
| --- | --- |
| **Sistema operativo** | Windows 10 u 11 (64 bits) |
| **Trimble Connect** | Cuenta con acceso al proyecto (rol *Project Admin* para instalar la extensión una sola vez; cualquier miembro del proyecto puede usarla después) |
| **Autodesk Navisworks** | Navisworks Manage o Simulate 2024, 2025, 2026, 2027 o superior *(opcional si solo deseas descargar archivos sin federar)* |
| **Autodesk AutoCAD** | AutoCAD (no LT) 2024 o superior, incluido AutoCAD con Plant 3D *(solo para las salidas DWG; sin AutoCAD se entregan DXF)* |
| **Runtime (.NET)** | [SDK de .NET 10](https://dotnet.microsoft.com/download) para `dotnet run` y para compilar, la primera vez, el lector de geometría de Navisworks; **ninguno** si usas el `.exe` autocontenido con la carpeta `plugins` ya compilada |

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
dotnet run -c Release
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
5. Si necesitas AutoCAD, en la sección **3. Salidas para AutoCAD** marca DWG 3D, Flatshot (y sus vistas) o Planta 2D.
6. Pulsa **Descargar Limpio y Federar en Navisworks** (o **Descargar, Federar y Generar DWG** si marcaste salidas AutoCAD).

### Cómo se generan los DWG
1. Navisworks abre el federado sin interfaz (`Roamer.exe -NoGui`) y el plugin `TFedNavisExtract` guarda la geometría de cada objeto en `CAD\<federado>.tfmesh`. El plugin se compila solo la primera vez contra tu versión de Navisworks (necesita el SDK de .NET).
2. El Agente limpia cada malla, separa cuerpos sueltos y tapa agujeros planos (extremos de tubería).
3. AutoCAD Core Console (`accoreconsole.exe`) convierte cada cuerpo con `MESHSMOOTH` + `CONVTOSOLID` y devuelve el modelo a sus coordenadas UTM.
4. Flatshot y planta se calculan en el Agente (proyección + líneas ocultas con Clipper2) y AutoCAD los guarda como DWG.

Todo queda en `<carpeta de descarga>\CAD`. Para probar solo la parte CAD con una escena de ejemplo: `TrimbleFederatorAgent.exe --autoprueba C:\TrimbleFederado\Autoprueba`.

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
├── agent/                            # Agente Local de Windows en C# (.NET 10)
│   ├── Program.cs                    # API local (localhost:5179) con jobs async y cancelación
│   ├── Models/ApiModels.cs           # Modelos de datos y estado de progreso
│   ├── ThirdParty/Clipper2/          # Recorte de polígonos (Boost License) para flatshot
│   └── Services/
│       ├── TrimbleApiService.cs      # Cliente REST multi-región + árbol de archivos + versionId/md5
│       ├── NavisworksService.cs      # Autodetección 2024-2027+ y FiletoolsTaskRunner.exe
│       ├── JobManager.cs             # Gestión de trabajos en segundo plano y cancelación
│       └── Cad/                      # Salidas AutoCAD: extracción, 3D Solid, flatshot, planta 2D
├── plugins/TFedNavisExtract/         # Plugin de Navisworks que extrae la geometría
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
- [x] Árbol de carpetas desplegable con selección por archivo
- [x] Salidas AutoCAD: DWG 3D Solid, Flatshot y Planta 2D
- [ ] Plugin de federación por Xrefs para **AutoCAD Plant 3D**

---

Desarrollado por **Gabotoxic** (`aticogabo-oss`). Si te resulta útil, deja una estrella en el repositorio.
