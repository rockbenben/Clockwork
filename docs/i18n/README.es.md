<div align="center">

<img src="../../assets/logo-256.png" width="112" alt="Clockwork">

# Clockwork

**Pon en piloto automático las tareas repetitivas de tu PC**

Abre tus aplicaciones automáticamente al iniciar sesión · recordatorios programados · un toque para ejecutar toda una rutina

**[⬇ Descargar para Windows](https://github.com/rockbenben/Clockwork/releases/latest)**

[![License: MIT](https://img.shields.io/badge/license-MIT-green.svg)](../../LICENSE) [![365 Open Source Plan #020](https://img.shields.io/badge/365%20Open%20Source%20Plan-%23020-3466b2)](https://github.com/rockbenben/365opensource)

</div>

<div align="center">

[English](../../README.md) · [简体中文](../../README.zh.md) · [繁體中文](README.zh-Hant.md) · [日本語](README.ja.md) · [한국어](README.ko.md) · [Deutsch](README.de.md) · **Español** · [Français](README.fr.md) · [Italiano](README.it.md) · [Nederlands](README.nl.md) · [Português](README.pt.md) · [Русский](README.ru.md) · [Türkçe](README.tr.md) · [Tiếng Việt](README.vi.md) · [ไทย](README.th.md) · [Bahasa Indonesia](README.id.md) · [हिन्दी](README.hi.md) · [العربية](README.ar.md)

</div>

![Lista de inicio de Clockwork con referencias a acciones compartidas](../../assets/screenshot.png)

## Qué hace

- 🚀 **Lista de inicio** — abre en orden tus aplicaciones de cada día al iniciar sesión, con retardo, condición de día y estilo de ventana por paso; cierra, enfoca o silencia cosas por el camino. Los pasos también pueden condicionarse a lo que hace el equipo: solo mientras una aplicación se ejecuta (o no), solo con corriente o solo con batería, solo si existe un archivo o carpeta.
- ⏰ **Tareas programadas** — Programa recordatorios o ejecuta una acción compartida o una acción editable guardada con la tarea. Las mismas opciones están disponibles después de **Sí**. Usa una hora o eventos como desbloqueo, reactivación o inactividad; las tareas nuevas se ejecutan una vez de forma predeterminada. Los recordatorios rápidos de la bandeja ofrecen 5–60 minutos.
- 🎛️ **Acciones** — la lista principal muestra definiciones compartidas de la biblioteca. Crea, edita o copia acciones compuestas, o combínalas como referencias. Paneles, atajos, inicio y tareas programadas usan el mismo motor; mostrar en la bandeja añade una entrada independiente. Variables, enlaces de parámetros, If/Else y bucles forman el flujo de datos. Incluye plantillas.
- 🧹 **Elementos de inicio del sistema** — todo lo que se inicia solo en tu PC, en una lista: desactiva lo que no necesites (desactivado, no eliminado) o traspásalo a tu propia lista de inicio.
- 🔌 **Puertos** — cada puerto TCP en escucha, junto al proceso que lo ocupa y al proyecto del que salió: haz doble clic en una fila para abrir `localhost:3000` en el navegador y clic derecho para liberar el puerto, finalizando todos los procesos que lo ocupan junto con sus procesos secundarios. De forma predeterminada solo aparecen los servicios iniciados desde tus propios directorios de proyecto, así que el servidor de desarrollo que olvidaste cerrar no queda enterrado bajo apps de chat y servicios del sistema.
- ⚡ **Panel rápido** — una tecla (por defecto `Ctrl+Alt+Space`) abre una rejilla de mosaicos justo donde ya está el ratón: tus propias acciones, más reejecutar la lista, detener, no molestar y abrir la ventana. Haz clic en un mosaico, o llega a él con las flechas y pulsa Intro; **Esc** o un clic fuera lo cierra. También está en el menú del área de notificación, así que borrar la tecla apaga el atajo, no la función. ¿Prefieres el ratón? Activa **mantener pulsado el botón central** y se abre sin tocar el teclado; el clic central normal sigue funcionando. Las páginas del panel las creas y las ordenas tú en el gestor de paneles, y cada casilla de una página es una sola operación: así conviven bloquear la pantalla, silenciar, abrir una app, abrir una URL y «ejecutar un grupo entero». Cuando acumules muchas páginas, agrúpalas: **la fila superior elige una categoría y la columna izquierda lista las páginas de esa categoría**; ambas se ordenan arrastrando. Sin categorías todo queda en *Sin categoría* y la fila de categorías ni siquiera aparece. ¿No la usas en absoluto? **Ajustes → Usar el panel rápido** desactiva la función en sí, atajo y botón central a la vez.
- 🖱️ **Gestos del ratón** — formas compartidas de ocho direcciones que enlazan acciones de la biblioteca en escenas globales o de programa. Dibuja, asigna y guarda. Las reglas de programa pueden reemplazar o bloquear la herencia; eliminarlas la restaura. El interruptor general está desactivado al inicio. Incluye estilo, exclusiones y estado de escucha. Espera unos 0,2 s antes de arrastrar con el botón derecho.

> **Detenlo cuando quieras** — el botón de detención al final de la barra de pestañas (solo aparece mientras algo se ejecuta), bandeja → **Detener acciones en curso**, o el atajo de pánico global (por defecto `Ctrl+Alt+Q`). Las esperas largas se cortan, no se aguantan.

## Requisitos

| Aspecto | Detalle |
| --- | --- |
| **Sistema** | Windows 10/11 (x64) · Windows 11 (ARM64) |
| **Instalación** | Instalador x64 o ZIP portátil para x64 y ARM64 |
| **Administrador** | Solo para «Iniciar al iniciar sesión» y para los pasos que marques **ejecutar como administrador** |
| **Tu configuración** | `clockwork.settings.json` + `clockwork.actions.json` junto al exe (o `%APPDATA%\Clockwork\` si esa carpeta era de solo lectura en el primer arranque; después se queda donde quedó) — nada sale del equipo |
| **Interfaz** | 18 idiomas y tema claro / oscuro. El idioma sigue a Windows en el primer arranque; el tema empieza en oscuro y puede seguir a Windows |

**Límites.** Para actualizar una copia instalada, ejecuta el instalador de la nueva versión. Para la portátil, cierra Clockwork y sustituye el ejecutable. Clockwork puede descargar la actualización portátil (desactivado por defecto; marca **Buscar actualizaciones al iniciar** en **Ajustes**). Los lanzadores en sandbox bloquean enviar-teclas, acciones de ratón, acciones de ventana, activar-si-ya-se-ejecuta y volumen (recibirás un aviso claro; el simple «ejecutar programa» sigue funcionando). El remapeo de teclas y la expansión de texto quedan fuera del alcance — ese es el trabajo de AutoHotkey.

## Primeros pasos

1. Elige el paquete que corresponda entre los archivos de la versión en [Releases](https://github.com/rockbenben/Clockwork/releases).
   - **`Clockwork-<versión>-setup.exe`** — Instala Clockwork para el usuario actual en x64 e incluye el entorno de ejecución de .NET.
   - **`Clockwork-<versión>-win-{x64,arm64}.zip`** — Incluye el entorno de ejecución. Descarga y descomprime el ZIP de tu arquitectura.
   - **`Clockwork-<versión>-win-{x64,arm64}-needs-dotnet10.zip`** — ZIP compacto. Instala primero el [entorno de ejecución de escritorio de .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0) para la arquitectura elegida.
2. Haz doble clic para abrir Ajustes. Los recordatorios de ejemplo y el interruptor general de gestos del ratón empiezan desactivados. Crea acciones en la biblioteca o añádelas desde plantillas y configura sus entradas.
3. Para ejecutarlo en cada arranque: en la pestaña **Ajustes**, marca **Iniciar al iniciar sesión** (registra una tarea programada con permisos de administrador, así no hay una avalancha de avisos de UAC al arrancar).

Después se queda en la bandeja: doble clic en el icono para abrir la ventana, y el botón de cerrar solo vuelve a ocultarla. Para salir de verdad, usa **Salir** en el clic derecho de la bandeja.

> [!IMPORTANT]
> **El exe no está firmado**, así que SmartScreen muestra «Windows protegió su PC» en el primer arranque — haz clic en **Más información → Ejecutar de todas formas**. Algún antivirus también puede alertar: escribir claves Run del registro y tareas programadas es justo lo que hace un gestor de arranque… y también lo que hace el malware; desde fuera no se distinguen. Si prefieres no aceptarlo por confianza, [compílalo tú mismo](../../CONTRIBUTING.md) — mismo resultado, binario propio. Cada release incluye además un `SHA256SUMS.txt` y una atestación de compilación de GitHub: `gh attestation verify <archivo> -R rockbenben/Clockwork` demuestra que la descarga fue compilada por la CI de este repositorio, no en el portátil de alguien.

**Guía completa** — cada campo, cada caso límite: [English](../USAGE.md) · [中文](../USAGE.zh.md)

## Consejos

- **Edita acciones guardadas** desde la página de acciones. Los recordatorios usan una definición compartida o un contenido privado.
- **Reordena las filas arrastrando.** Usa los controles del editor compuesto para mover pasos y bloques.
- **Prueba el borrador antes de guardar.** Guarda la biblioteca para publicar la definición en sus entradas compartidas.
- **Duplicar crea un contenido independiente.** Las referencias del panel, atajos, inicio y gestos se eliminan por separado; se muestran las dependencias antes de borrar una definición.
- Hacer doble clic en `Clockwork.exe` solo abre la ventana; **no** vuelve a ejecutar la lista de inicio. Para eso usa **Reejecutar lista de inicio** de la bandeja. — pregunta primero y muestra lo que esta ejecución repetiría.

## Sobre el Plan 365 de código abierto

Proyecto **#020** del [Plan 365 de código abierto](https://github.com/rockbenben/365opensource) — una persona + IA, más de 300 proyectos de código abierto en un año.

[Envía tu idea →](https://365.aishort.top/) · [Discord](https://discord.gg/PZTQfJ4GjX) · [Telegram](https://t.me/aishort_top)
