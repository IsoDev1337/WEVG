# WEVG — Wallpaper Engine Visualizer Generator

[English](README.md) | **Español**

Miniapp open source para Windows que graba el wallpaper que tienes puesto en **Wallpaper Engine** y lo combina con una canción (WAV o MP3) para generar un **visualizer en vídeo** de alta calidad — un `.mp4` o `.mkv` que dura exactamente lo que dura la canción.

[![Latest release](https://img.shields.io/github/v/release/IsoDev1337/WEVG?label=Download%20.exe&style=for-the-badge)](https://github.com/IsoDev1337/WEVG/releases/latest)
[![Build & Release](https://img.shields.io/github/actions/workflow/status/IsoDev1337/WEVG/release.yml?style=for-the-badge&label=build)](https://github.com/IsoDev1337/WEVG/actions)

---

## Descarga

Ve a la [**página de Releases**](https://github.com/IsoDev1337/WEVG/releases/latest), baja el último `WEVG.exe` y haz doble clic. **Sin instalador y sin instalar .NET** — el runtime va incluido dentro.

Lo único que necesitas es **Wallpaper Engine** (Steam), que se detecta solo. La primera vez que crees un vídeo, WEVG te ofrece **descargar FFmpeg por ti** (un clic, ~104 MB, una sola vez) y lo deja junto al exe — nada que buscar ni configurar a mano.

Requiere **Windows 10 1903 (build 18362) o superior** (lo exige la API de captura).

---

## Qué hace

1. Al abrirla detecta tu instalación de Wallpaper Engine (registro de Steam + `libraryfolders.vdf`) y tu wallpaper activo (`config.json` de WE), mostrando su título y vista previa.
2. Eliges una canción, pulsas **Generate visualizer** y ves avanzar la barra de progreso.
3. Obtienes un vídeo con sincronía A/V perfecta: el número total de frames lo fija la duración de la canción, y al vídeo se muxea **el archivo de audio original** — nunca una re-grabación, con su volumen exacto.

## Imagen de portada

Además del vídeo, el botón **Capture cover** guarda un PNG de alta calidad del wallpaper — ideal para la portada. Eliges la relación de aspecto:

- **Original** — la misma que la resolución seleccionada.
- **Cuadrada 1:1** — el mayor cuadrado centrado.
- **Personalizada** — cualquier relación `An:Al` (p. ej. `4:5` Instagram, `16:9` banner, `3:1` panorámica).

Siempre recorta el **área máxima** de la relación elegida desde el centro de la captura — sin escalar, sin barras negras.

## Cómo funciona

1. **Detección** — Steam vía registro → bibliotecas de `libraryfolders.vdf` → `wallpaper_engine\wallpaper64.exe`. El wallpaper activo sale de `selectedwallpapers → file` en el `config.json` de WE.
2. **Ventana oculta** — `wallpaper64.exe -control openWallpaper -playInWindow ...` renderiza el wallpaper en una ventana sin bordes que se mueve fuera de la pantalla, así nunca la ves (opcional — ver abajo).
3. **Captura** — Windows Graphics Capture (DWM) sobre esa ventana, a su tamaño real; cada frame BGRA se copia a un búfer de CPU.
4. **Audio** — NAudio reproduce la canción por la salida por defecto (es lo que WE "escucha", para que los wallpapers audio-reactivos se muevan con la música). Al vídeo va el **archivo original**, sin pérdida.
5. **Codificación** — los frames entran por el stdin de FFmpeg con cadencia de precisión de 1 ms; si el tamaño de la ventana difiere de la resolución pedida, FFmpeg reescala con lanczos.

## Opciones

- **Resoluciones para cada plataforma** — horizontales (4K / QHD / Full HD / HD, 16:9) más presets verticales y cuadrado para redes: 1080×1920 (9:16 Reels/TikTok/Stories), 1080×1350 (4:5 Instagram), 1080×1080 (1:1) y 720×1280.
- **Vista previa en vivo** — una miniatura de lo que se está capturando, actualizada varias veces por segundo, para ver de un vistazo si el wallpaper reacciona y cancelar antes si no — sin esperar a que acabe todo el export.
- **Selector visual de wallpapers** — una lista con miniaturas y buscador de todos los wallpapers instalados (Workshop + tus proyectos), en vez de navegar carpetas con números.
- **Cancelar no pierde tu trabajo** — al cancelar se finaliza el vídeo parcial y se te pregunta si conservarlo o borrarlo.
- **Selector de dispositivo de reproducción** — la canción debe sonar para que los wallpapers audio-reactivos reaccionen, pero no hace falta oírla: elige una salida sin nada conectado (p. ej. el HDMI del monitor) y la app la convierte temporalmente en predeterminada, restaurando la tuya al acabar. El cambio se hace *antes* de abrir la ventana del wallpaper, que es cuando WE engancha su captura de audio. Si el wallpaper no reacciona, pon el dispositivo de audio de Wallpaper Engine en "Predeterminado" en sus ajustes.
- **Tu audio no se corta** — las apps que estén sonando al empezar la grabación (Spotify, navegador...) se fijan automáticamente a tu dispositivo real (el mismo enrutado por app del mezclador de volumen de Windows) para que no se vayan a la salida silenciosa; los pines se quitan al terminar.
- **Ocultar la ventana del wallpaper durante la grabación** — mantiene la ventana fuera de pantalla. Si el resultado va a tirones o apenas reacciona a la música, desmárcala: algunos sistemas limitan el renderizado de ventanas fuera de pantalla.
- **Cerrar la ventana del wallpaper al terminar** — usa el comando `closeWallpaper` del propio Wallpaper Engine, así WE y tu fondo de escritorio siguen funcionando.
- **Detección automática de codificador** — al arrancar, la app prueba FFmpeg y preselecciona el mejor codificador por hardware disponible (NVENC → Quick Sync → AMF), con x264 como respaldo.

## Desde la línea de comandos

Sin argumentos, WEVG abre su ventana. Con una orden, trabaja sin ella: sirve para grabar varios fondos seguidos o para manejarlo desde otro programa.

```powershell
# Graba el fondo mientras suena la canción
Start-Process .\WEVG.exe -Wait -NoNewWindow -ArgumentList 'record --wallpaper "Mi fondo" --audio "C:\musica\tema.wav" --out "C:\videos\tema.mp4" --size 1920x1080 --fps 60'

# Solo de 0:45 a 1:15
Start-Process .\WEVG.exe -Wait -NoNewWindow -ArgumentList 'record --wallpaper "Mi fondo" --audio "C:\musica\tema.wav" --out "C:\videos\trozo.mp4" --from 45 --duration 30'
```

- `record` graba el fondo, `cover` guarda una imagen, `list` enseña los fondos instalados y `devices`, los dispositivos de sonido. `WEVG --help` los explica con todas sus opciones.
- `--wallpaper` admite un `project.json`, su carpeta o el título exacto de un fondo instalado. Los que vienen del Workshop se rechazan salvo que añadas `--allow-workshop`: son de otra persona, así que úsalo solo en privado o con el permiso de su autor.
- `--json` escribe un objeto JSON por línea (progreso, avisos y resultado) y deja cancelar escribiendo `cancel` en la entrada. Mantén esa entrada abierta hasta que acabe: cerrarla también cancela, para que WEVG no siga solo si el otro programa se cae. El código de salida dice qué ha fallado (`WEVG --help` los lista).
- No descarga FFmpeg, como sí hace la ventana: tiene que estar junto a `WEVG.exe`, en el PATH o en `--ffmpeg`.
- Solo una grabación a la vez, con o sin ventana. Si matan a WEVG a medias, la siguiente grabación devuelve antes el dispositivo de sonido y el fondo que había.
- La canción suena de verdad y se tarda lo que dure, igual que con la ventana: es lo que escucha el fondo.

## Calidad

- **Vídeo**: x264 con CRF configurable (16 por defecto ≈ visualmente transparente; 0 = sin pérdida) o codificadores por GPU (NVENC / Quick Sync / AMF). Para 4K o 60 fps se recomienda GPU: la codificación es en tiempo real y, si no llega, el vídeo mantiene la duración correcta pero puede repetir frames (la app te avisa en vivo si ocurre).
- **Audio**: AAC 320 kbps en `.mp4`, o **sin pérdida** en `.mkv` (WAV → FLAC, MP3 → copia bit a bit del original).

## Limitaciones y notas

- **No minimices** la ventana del wallpaper durante la grabación si está visible (Windows no compone ventanas minimizadas). Puede estar tapada por otras sin problema.
- En Windows 10 puede aparecer el borde amarillo de captura alrededor de la ventana (no sale en el vídeo).
- Los wallpapers de tipo **application** no pueden abrirse en ventana; los tipos *scene*, *video* y *web* funcionan.
- Los wallpapers audio-reactivos reaccionan a lo que suena por el dispositivo de salida por defecto, así que la canción se reproduce en alto durante la grabación. Para grabar en silencio, configura un cable de audio virtual (p. ej. VB-Cable) como dispositivo por defecto.
- Respeta los derechos de los autores de los wallpapers del Workshop y de la música que utilices.

## Compilar desde el código

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true
```

El exe único self-contained queda en `bin\Release\net8.0-windows10.0.19041.0\win-x64\publish\` (~75 MB, sin necesidad de instalar .NET). Para un build más pequeño dependiente del runtime, usa `--self-contained false`.

## Licencia

MIT — ver [LICENSE](LICENSE).
