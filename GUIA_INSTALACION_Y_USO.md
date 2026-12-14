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
1. Instala [.NET Runtime / SDK](https://dotnet.microsoft.com/download) (si aún no lo tienes).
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
   Trimble Federation Gabotoxic Agent v1.1.0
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

> **Nota sobre antivirus (AVG, Avast, Windows Defender):** Al ser un ejecutable propio sin firma digital comercial, algunos antivirus muestran un aviso heurístico (`IDP.Generic`). Si ocurre, selecciona **Más opciones → Crear excepción / Permitir**, o usa la **Opción A** con `dotnet`.

---

## 4. Cómo usar Trimble Federation Gabotoxic paso a paso

1. **Abre tu Agente Local** en Windows (`http://localhost:5179`).
2. En **Trimble Connect Web**, haz clic en el ícono azul de **Trimble Federation Gabotoxic** en la barra izquierda.
3. Si es tu primera vez, Trimble Connect mostrará **Request Permissions** → pulsa **Allow** (autoriza a leer los archivos con tus propios permisos de usuario).
4. Pulsa el botón azul **Abrir Consola Local en mi PC (Recomendado)**.
   - Se abrirá una nueva pestaña en `http://localhost:5179` con tu proyecto y sesión ya conectados en verde:
     - `Trimble: Sesión recibida`
     - `Agente PC: Conectado (v1.1.0)`
5. **Sección 1 — Carpetas del Proyecto:**
   - Espera unos segundos a que cargue el árbol de carpetas.
   - Usa los botones **Todas** / **Ninguna** o marca solo las disciplinas que quieres federar.
   - Selecciona los formatos a incluir (`.ifc`, `.rvt`, `.dwg`, `.nwc`, `.nwd`, `.dgn`, `.skp`).
6. **Sección 2 — Configuración de Descarga y Federación:**
   - **Carpeta local de descarga:** por ejemplo `C:\TrimbleFederado\MI_PROYECTO`.
   - **Nombre del archivo federado:** nombre final del modelo.
   - **Formato de salida:**
     - **`.nwf` (Recomendado para trabajo diario):** ultra rápido, enlaza los modelos descargados.
     - **`.nwd` (Para entregas):** empaqueta toda la geometría en un solo archivo compartible.
   - **Versión de Navisworks instalada:** elige entre las versiones detectadas (2024, 2025, 2026, 2027...).
   - **Modo rápido (recomendado):** omite `.rvt` / `.dwg` pesados si la misma carpeta ya tiene su versión ligera `.nwc` o `.ifc`.
   - **Abrir automáticamente el modelo federado en Navisworks al finalizar:** abre tu federado apenas termine.
7. Pulsa **Descargar Limpio y Federar en Navisworks** (o **Solo Descargar** si únicamente quieres bajar las carpetas actualizadas).
8. Observa la **barra de progreso y el Registro de Actividad en vivo**. Si deseas detener el proceso en cualquier momento, pulsa el botón rojo **Cancelar Proceso**.

---

## 5. Solución rápida de problemas

| Situación | Solución |
| --- | --- |
| Sale `AppId not found` al instalar | Cambia la opción superior de **App ID** a **Manifest URL** antes de pegar el enlace. |
| Sale `Agente PC: Desconectado` dentro de Trimble Connect | Es normal por el bloqueo de red local de Edge/Chrome en iframes. Solo pulsa **Abrir Consola Local en mi PC (Recomendado)**. |
| Error `Bind()` en PowerShell al iniciar el agente | Ya había otra ventana del agente abierta usando el puerto `5179`. Ciérrala o ejecuta `Stop-Process -Name TrimbleFederatorAgent -Force` antes de iniciar. |
| La primera federación tarda muchos minutos | Ocurre si incluiste muchos `.rvt` / `.dwg` pesados por primera vez. Activa **Modo rápido**, desmarca `.rvt`/`.dwg` si ya tienes `.nwc`/`.ifc`, o usa formato de salida **`.nwf`**. |
| Quieres alojar tu propia copia en tu GitHub | Ejecuta `.\set-github-url.ps1 -GitHubUser "TU_USUARIO"` y activa **GitHub Pages (Source: GitHub Actions)** en tu repositorio. |
