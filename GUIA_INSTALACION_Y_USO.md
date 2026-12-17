# Instructivo Completo de Instalación y Uso — Trimble Federation Gabotoxic

Esta guía explica paso a paso cómo instalar y utilizar **Trimble Federation Gabotoxic** en cualquier proyecto de Trimble Connect y cualquier computadora con Windows + Navisworks.

---

## 1. ¿Qué hace esta herramienta?

1. Se integra como un botón propio dentro de tu proyecto en **Trimble Connect Web**.
2. Descarga las carpetas y disciplinas que elijas de forma **100 % unidireccional** (solo lectura desde la nube), verificando `versionId` y `md5` para **no duplicar archivos** y evitar los errores de *Trimble Connect Sync*.
3. Detecta automáticamente tu versión instalada de **Autodesk Navisworks (2024, 2025, 2026, 2027+)** y construye el modelo federado (`.nwd` o `.nwf`) con un solo clic.

> **Costo:** \$0. No requiere IA, no requiere suscripciones extra ni permisos de Administrador de Cuenta de Trimble Connect.

---

## 2. Instalación en Trimble Connect Web (Solo la primera vez por proyecto)

> Necesitas ser **Administrador de Proyecto** (*Project Admin*) en ese proyecto. Una vez activada, **todos los miembros del proyecto** podrán ver y usar la extensión.

1. Ingresa a tu proyecto en **Trimble Connect Web**.
2. Haz clic en **Settings (ícono de engranaje)** en la parte inferior de la barra azul izquierda.
3. Entra a **Apps & Capabilities**.
4. Haz clic en **+ Add Custom** (parte superior).
5. Asegúrate de seleccionar la opción **Manifest URL** *(no "App ID")*.
6. Pega exactamente esta URL en **Capability Manifest URL**:
   ```
   https://aticogabo-oss.github.io/trimble-federator/manifest.json
   ```
7. Pulsa **Add**.
8. Busca **Trimble Federation Gabotoxic** en la lista y activa el **interruptor azul** de la derecha (*Status: Enabled*).
9. Recarga el navegador con **`Ctrl + F5`**.
10. Verás aparecer el **ícono azul con tres capas blancas** en la barra izquierda de tu proyecto.

---

## 3. Instalación y arranque del Agente Local en Windows

El navegador web no tiene permiso para ejecutar Navisworks ni escribir carpetas en tu disco, por eso cada usuario ejecuta el **Agente Local** en su computadora.

### Opción A — Ejecutar con `dotnet` (recomendado si tienes antivirus estricto como AVG/Avast)
1. Instala el [SDK de .NET 10](https://dotnet.microsoft.com/download) (si aún no lo tienes). Para comprobarlo: `dotnet --list-sdks` debe mostrar una versión `10.x`.
2. Descarga o clona el repositorio:
   ```powershell
   git clone https://github.com/aticogabo-oss/trimble-federator.git
   ```
3. Entra a la carpeta `agent` y ejecútalo:
   ```powershell
   cd trimble-federator\agent
   dotnet run -c Release
   ```
4. Verás la consola indicando:
   ```text
   Trimble Federation Gabotoxic Agent v1.2.0
   Escuchando en: http://localhost:5179
   ```
   *Deja esa ventana abierta mientras descargas y federas.*

### Opción B — Compilar un `.exe` portátil para compartir con tu equipo
Si quieres pasarle un único archivo `.exe` a compañeros que no tienen `.NET` instalado:
```powershell
cd trimble-federator\agent
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
```
Esto genera `agent\publish\TrimbleFederatorAgent.exe`.

Si en esa PC vas a generar DWG, copia también junto al `.exe` la carpeta `plugins` que se crea en `agent\bin\Release\net10.0\plugins` después de la primera exportación a AutoCAD en una PC con el SDK. Así no hace falta compilar el lector de Navisworks en cada equipo (debe ser la misma versión de Navisworks).

> **Nota sobre antivirus (AVG, Avast, Windows Defender):** Al ser un ejecutable propio sin firma digital comercial, algunos antivirus muestran un aviso heurístico (`IDP.Generic`). Si ocurre, selecciona **Más opciones → Crear excepción / Permitir**, o usa la **Opción A** con `dotnet`.

---

## 4. Cómo usar Trimble Federation Gabotoxic paso a paso

1. **Abre tu Agente Local** en Windows (`http://localhost:5179`).
2. En **Trimble Connect Web**, haz clic en el ícono azul de **Trimble Federation Gabotoxic** en la barra izquierda.
3. Si es tu primera vez, Trimble Connect mostrará **Request Permissions** → pulsa **Allow** (autoriza a leer los archivos con tus propios permisos de usuario).
4. Pulsa el botón azul **Abrir Consola Local en mi PC (Recomendado)**.
   - Se abrirá una nueva pestaña en `http://localhost:5179` con tu proyecto y sesión ya conectados en verde:
     - `Trimble: Sesión recibida`
     - `Agente PC: Conectado (v1.2.0)`
5. **Sección 1 — Carpetas y archivos del proyecto:**
   - Espera unos segundos a que cargue el árbol (lee carpetas y archivos).
   - Abre cada carpeta con la flecha ▸. Dentro verás sus archivos con su formato y tamaño.
   - Marca o desmarca carpetas completas o archivos sueltos. El contador `marcados/total` de cada carpeta te muestra lo que va a bajar.
   - Usa el buscador para encontrar archivos por nombre, y **Desplegar todo** / **Plegar todo** para revisar rápido.
   - Selecciona los formatos a incluir (`.ifc`, `.rvt`, `.dwg`, `.nwc`, `.nwd`, `.dgn`, `.skp`). Los archivos de otros formatos no aparecen en el árbol.
   - La selección se guarda para ese proyecto: la próxima vez aparece igual.
6. **Sección 2 — Configuración de Descarga y Federación:**
   - **Carpeta local de descarga:** por ejemplo `C:\TrimbleFederado\MI_PROYECTO`.
   - **Nombre del archivo federado:** nombre final del modelo.
   - **Formato de salida:**
     - **`.nwf` (Recomendado para trabajo diario):** ultra rápido, enlaza los modelos descargados.
     - **`.nwd` (Para entregas):** empaqueta toda la geometría en un solo archivo compartible.
   - **Versión de Navisworks instalada:** elige entre las versiones detectadas (2024, 2025, 2026, 2027...).
   - **Modo rápido (recomendado):** omite `.rvt` / `.dwg` pesados si la misma carpeta ya tiene su versión ligera `.nwc` o `.ifc`.
   - **Abrir automáticamente el modelo federado en Navisworks al finalizar:** abre tu federado apenas termine.
7. **Sección 3 — Salidas para AutoCAD (opcional):**
   - **DWG 3D:** cada objeto queda como `3DSOLID`. No se dejan mallas, polyface ni polymesh: si un objeto no cierra como sólido se descarta y el registro dice cuántos fueron.
   - **Flatshot:** elige las vistas (Planta, Frontal, Posterior, Izquierda, Derecha e isométricas). La planta queda en sus coordenadas reales, las elevaciones debajo con sus cotas Z reales y las isométricas a la derecha.
   - **Planta 2D:** un DWG solo con la vista de planta.
   - **Líneas ocultas:** van en la capa `<modelo> OCULTO` con línea HIDDEN.
   - **AutoCAD para generar los DWG:** el Agente detecta `accoreconsole.exe` de AutoCAD 2024+ (no LT).
   - Los archivos quedan en `<carpeta de descarga>\CAD`. La primera vez el Agente compila el lector de geometría de Navisworks (1 a 2 minutos).
8. Pulsa **Descargar, Federar y Generar DWG** (o **Descargar Limpio y Federar en Navisworks** si no marcaste salidas AutoCAD, o **Solo Descargar**).
9. Observa la **barra de progreso y el Registro de Actividad en vivo**. Al terminar aparece la lista de archivos generados. Si deseas detener el proceso en cualquier momento, pulsa el botón rojo **Cancelar Proceso**.

---

## 5. Solución rápida de problemas

| Situación | Solución |
| --- | --- |
| Sale `AppId not found` al instalar | Cambia la opción superior de **App ID** a **Manifest URL** antes de pegar el enlace. |
| Sale `Agente PC: Desconectado` dentro de Trimble Connect | Es normal por el bloqueo de red local de Edge/Chrome en iframes. Solo pulsa **Abrir Consola Local en mi PC (Recomendado)**. |
| Error `Bind()` en PowerShell al iniciar el agente | Ya había otra ventana del agente abierta usando el puerto `5179`. Ciérrala o ejecuta `Stop-Process -Name TrimbleFederatorAgent -Force` antes de iniciar. |
| La primera federación tarda muchos minutos | Ocurre si incluiste muchos `.rvt` / `.dwg` pesados por primera vez. Activa **Modo rápido**, desmarca `.rvt`/`.dwg` si ya tienes `.nwc`/`.ifc`, o usa formato de salida **`.nwf`**. |
| Sale `NETSDK1045` (el SDK no admite .NET 11) | Estás en una versión antigua del repositorio. Actualiza con `git pull`; desde la v1.2.0 el Agente usa .NET 10. |
| El DWG 3D tiene menos objetos que el federado | Son cuerpos abiertos que AutoCAD no pudo cerrar como 3D Solid. Revisa `CAD\_<nombre>_autocad.log`. |
| "Navisworks no ejecutó el plugin de extracción" | Revisa `CAD\<nombre>.tfmesh.navis.log`. Comprueba que el SDK de .NET 10 esté instalado para compilar el plugin la primera vez. |
| Quieres probar solo la parte AutoCAD | Ejecuta `TrimbleFederatorAgent.exe --autoprueba C:\TrimbleFederado\Autoprueba` (o `dotnet run -c Release -- --autoprueba C:\TrimbleFederado\Autoprueba`). |
| Quieres alojar tu propia copia en tu GitHub | Ejecuta `.\set-github-url.ps1 -GitHubUser "TU_USUARIO"` y activa **GitHub Pages (Source: GitHub Actions)** en tu repositorio. |
