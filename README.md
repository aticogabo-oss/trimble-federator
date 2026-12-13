# Trimble Federator (Trimble Connect -> Navisworks 2022–2027+)

Extensión web para **Trimble Connect** + agente local de Windows (`.exe`) que:
- Descarga modelos de Trimble Connect de forma **100 % unidireccional** (validando `versionId` y `md5`), evitando los duplicados y errores de *Trimble Connect Sync*.
- Detecta automáticamente **cualquier versión instalada de Navisworks Manage o Simulate (2024, 2025, 2026, 2027+)** y genera el modelo federado (`.nwd` o `.nwf`) con un solo clic.
- Funciona con tu rol de **Administrador de Proyecto** (sin necesitar Administrador de Cuenta ni pagos adicionales).

## Estructura
- `web/`: Interfaz web + `manifest.json` para publicar gratis en **GitHub Pages**.
- `agent/`: Agente local en C# (.NET) que corre en Windows en `http://localhost:5179`.

## Paso 1: Publicar `web/` en GitHub Pages (1 sola vez)
1. Crea un repositorio en GitHub (por ejemplo `trimble-federator`) y sube este proyecto.
2. En GitHub ve a **Settings → Pages → Source: GitHub Actions** (o mueve el contenido de `web/` a `/docs` y elige **Deploy from a branch → main → /docs**).
3. Tu **Capability Manifest URL** será:
   `https://<tu-usuario>.github.io/trimble-federator/manifest.json`

## Paso 2: Instalar en Trimble Connect Web
1. Abre tu proyecto en Trimble Connect Web → **Settings → Apps & Capabilities → + Add Custom**.
2. Selecciona **Manifest URL**, pega `https://<tu-usuario>.github.io/trimble-federator/manifest.json` y pulsa **Add**.
3. Activa el interruptor azul a la derecha.

## Paso 3: Ejecutar el Agente en Windows
```powershell
cd agent
dotnet run
```
O compilar un `.exe` portátil para compartir con tu equipo:
```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
```
El archivo `agent/publish/TrimbleFederatorAgent.exe` puede copiarse a cualquier PC con Windows sin instalar .NET.
