# CloudSave

*[Read in English](README.en.md)*

**Tus partidas guardadas, en todos tus PCs.** CloudSave guarda las partidas de tus juegos en tu propio
Google Drive y las mantiene iguales en todos tus ordenadores, con Windows, Linux o macOS. Juegas en un
equipo, cierras el juego y, al abrirlo en otro, sigues donde lo dejaste.

![Biblioteca de CloudSave con varios juegos sincronizados](docs/img/principal.png)

🌐 [Web](https://musbeldeveloper.github.io/CloudSave/) ·
⬇️ [Descargar](https://github.com/MusbelDeveloper/CloudSave/releases/latest) ·
🔒 [Privacidad](https://musbeldeveloper.github.io/CloudSave/privacidad.html)

CloudSave está en español, inglés y japonés. Usa el idioma del sistema; puedes cambiarlo en Ajustes → «Idioma».

## Qué hace

- **Copia tus partidas en Google Drive**, en una carpeta `CloudSave` de tu propia cuenta. No hay
  servidores intermedios: tus partidas van de tu PC a tu Drive.
- **Las mantiene iguales en todos tus PCs.** Si juegas en el sobremesa y luego en el portátil, el
  portátil descarga la partida más reciente.
- **Funciona entre Windows, Linux y macOS**, también con juegos de Windows que juegas en Linux con Proton o Wine.
- **Encuentra las partidas de tus emuladores**, de Super Nintendo a PS4, y sincroniza cada juego por
  separado, aunque el emulador guarde todo en la misma carpeta.
- **Un backlog con logros**: horas jugadas, horas que quedan y logros de RetroAchievements de tu juego
  principal, que no te deja pasar al siguiente hasta terminarlo.
- **Sirve para cualquier juego**: basta con saber en qué carpeta guarda las partidas. Es útil sobre
  todo con juegos sin guardado en la nube, de GOG o de otras tiendas, emuladores o juegos con mods.
- **Guarda copias de seguridad**: las 5 últimas versiones de cada juego en Drive y una copia en tu PC
  antes de sobrescribir nada.
- **Puede funcionar solo, en segundo plano**: sube las partidas al cerrar el juego, sin que tengas que
  abrir CloudSave.

## Instalar

Descarga la última versión desde [Releases](https://github.com/MusbelDeveloper/CloudSave/releases/latest).
No hace falta instalar nada más.

**Windows 10 u 11 (64 bits):** descarga `CloudSave-…-Setup.exe` y ábrelo. No pide permisos de
administrador. Si Windows muestra «Windows protegió su PC», pulsa «Más información» →
«Ejecutar de todas formas»; sale porque el instalador aún no está firmado.

**Linux (x86-64):** descarga `CloudSave-…-x86_64.AppImage`, dale permiso de ejecución y ábrelo:

```sh
chmod +x CloudSave-*.AppImage
./CloudSave-*.AppImage
```

También puedes hacerlo desde el gestor de archivos (Propiedades → Permitir ejecutar como programa).
Para que aparezca en el menú de aplicaciones, puedes usar [Gear Lever](https://flathub.org/apps/it.mijorus.gearlever).

**macOS 11 o posterior:** descarga `CloudSave-…-macos-arm64.zip` (Apple Silicon) o
`CloudSave-…-macos-x64.zip` (Intel), descomprímelo y mueve `CloudSave.app` a Aplicaciones. macOS la bloqueará
la primera vez, porque no está firmada por Apple: después de intentar abrirla, ve a Ajustes del Sistema →
«Privacidad y seguridad» → «Abrir igualmente» (en macOS 14 o anterior también vale clic derecho → «Abrir»).
En una versión recién publicada, puede tardar un poco más en aparecer que las otras.

## Primeros pasos

1. **Conecta Google Drive.** Pulsa «Conectar Drive» y elige tu cuenta en el navegador. Si el navegador
   no se abre, CloudSave muestra un aviso con «Abrir de nuevo» y «Copiar enlace».
2. **Añade un juego.** Pulsa «Añadir juego» y escribe su nombre: CloudSave te sugiere juegos con su
   portada y, para la mayoría, **encuentra solo la carpeta donde guarda las partidas** (también la de
   los juegos de Windows en Linux con Proton). Compruébala; si no la encuentra, mira
   [cómo encontrarla](#dónde-guarda-las-partidas-mi-juego).

   ![Añadir un juego: CloudSave sugiere nombres con su portada](docs/img/anadir-juego.png)

3. **Sincroniza.** Pulsa «Sincronizar todo» o el botón de sincronizar de cada juego.

### En tus otros PCs

Instala CloudSave y conéctalo **a la misma cuenta de Google**. En la biblioteca verás
«Tienes estos juegos en Google Drive que no están en este PC», con un botón por juego. Pulsa uno,
comprueba la carpeta de partidas y guarda: CloudSave descarga sus partidas.

Si el otro PC tiene el mismo sistema, CloudSave te propone la carpeta que usa allí. Si no (por ejemplo,
el mismo juego en Windows y en Linux con Proton), elige la de este equipo: puede ser distinta en cada PC.

## Cómo sincroniza

Cada vez que sincronizas, CloudSave compara tus partidas con la última copia de Drive:

- **Solo han cambiado en este PC:** las sube.
- **Solo han cambiado en la nube** (jugaste en otro PC): las descarga.
- **Han cambiado en los dos sitios:** te pregunta cuáles quieres conservar. Nunca decide por ti.

Si eliges una, la otra no se pierde. Antes de sobrescribir tus partidas, CloudSave guarda una copia
de las de tu PC. Y en Drive se quedan las 5 últimas versiones de cada juego.

En el menú de cada juego (clic derecho) tienes también:

- **«Versiones anteriores…»:** las copias guardadas en Drive, con su fecha y el PC que las subió. Al
  restaurar una, pasa a ser la más reciente, así que tus otros PCs también la reciben.
- **«Restaurar desde la nube…»:** sustituye las partidas de este PC por la última copia de Drive.
- **«Subir ahora (forzar)»:** sube las partidas de este PC aunque en Drive haya algo más reciente.

Las copias que CloudSave guarda en tu PC antes de sobrescribir nada están en Ajustes →
«Abrir copias locales». Son archivos `.zip`: para recuperar una, descomprímela en la carpeta de
partidas con el juego cerrado.

### En segundo plano

En **Ajustes → «Sincronizar en segundo plano»**, CloudSave sigue funcionando con la ventana cerrada y
arranca solo al iniciar sesión en tu PC:

- Sube las partidas un minuto después de que dejen de cambiar, normalmente al cerrar el juego.
- Cada 15 minutos mira si hay partidas nuevas de tus otros PCs.
- Si hay un conflicto, no hace nada: lo verás marcado en la biblioteca para que decidas tú.

### Emuladores (de Super Nintendo a PS4)

Pulsa **«Emuladores»** en la biblioteca: CloudSave busca en tu PC las partidas de RetroArch, PCSX2,
DuckStation, Dolphin, PPSSPP, RPCS3, Vita3K, shadPS4, Citra, Cemu y Ryujinx, con su portada, y te deja
marcar los juegos que quieres guardar en la nube. **Cada juego se sincroniza por separado**, aunque el
emulador lo guarde todo en la misma carpeta: CloudSave solo toca los archivos de ese juego (el campo
«Archivos del juego» del juego, p. ej. `Mcd001.ps2` o `Super Metroid (USA).*`) y nunca borra los de otros.

**Actualiza antes CloudSave en todos tus PCs.** La versión 0.4.0 y las anteriores no distinguen los
juegos que comparten carpeta: si en uno de esos PCs descargas un juego de emulador, sustituirían toda la
carpeta y quitarían las partidas de los demás juegos (quedaría una copia en «Abrir copias locales»).

**Sincronización manual.** Para las tarjetas de memoria (PCSX2, DuckStation…) CloudSave propone
«Sincronizar a mano», porque el emulador las reescribe mientras juegas. El servicio en segundo plano no
las toca: cuando cambia la fecha de la tarjeta, el juego se marca con «Cambios sin sincronizar» y tú
pulsas «Sincronizar» al terminar la sesión. Puedes elegir este modo en cualquier juego (Editar →
«Sincronizar»).

**Tu propia configuración.** En Ajustes → Emuladores, «Editar mi configuración» crea
`emulators.json` en tu carpeta de configuración. Se suma a la de CloudSave: puedes añadir emuladores,
cambiar sus carpetas, quitarlos (`"disabled": true`) o usar solo los tuyos (`"useDefaults": false`).
Puedes guardarla en tu propio repositorio y apuntar a ella con la variable de entorno
`CLOUDSAVE_Emulators__ConfigFile`. CloudSave la valida al cargarla (solo rutas completas, sin `..`, con
límites de tamaño); si tiene un error, te lo dice y sigue con la suya.

```jsonc
{
  "version": 1,
  "emulators": [
    {
      "id": "pcsx2",              // mismo id: sustituye al de CloudSave
      "name": "PCSX2 (mi carpeta)",
      "platform": "ps2",
      "paths": { "linux": ["~/Juegos/PCSX2/memcards"], "windows": ["D:/PCSX2/memcards"] },
      "layout": "files",
      "include": ["*.ps2"],
      "manualByDefault": true
    }
  ],
  "titles": { "SLUS-21386": "Tales of the Abyss" }
}
```

Puedes ver la configuración completa de CloudSave, con todos los campos comentados, en Ajustes →
Emuladores → «Ver la configuración de CloudSave».

## Backlog

La página **«Backlog»** convierte tu lista de pendientes en un juego:

- **El primero es tu juego principal** y el resto queda **bloqueado** hasta que lo termines. No puedes
  mover ni quitar el principal una vez empezado.
- **Horas jugadas y horas que quedan.** Usa el cronómetro («Empezar a jugar») o, con el número de serie
  del juego (p. ej. `SLUS-21386`), CloudSave lee las horas que cuentan PCSX2 y DuckStation. La duración
  sale de IGDB, o pones la tuya.
- **Logros de RetroAchievements** del juego principal: pon tu usuario y tu clave de la API web en
  Ajustes → RetroAchievements. Cuando RetroAchievements dice que lo has terminado, CloudSave lo marca
  como superado y desbloquea el siguiente. La clave solo se guarda en tu PC, legible solo por ti.
- **Niveles y experiencia**: 1000 XP por juego terminado, más 10 XP por cada hora jugada en él y los puntos de tus
  logros.

El backlog se guarda en `backlog.json`, en tu carpeta de configuración (o donde diga
`CLOUDSAVE_Backlog__File`).

## Aspecto

CloudSave tiene un estilo callejero de principios de los 2000: colores vivos, contornos gruesos como
pegatinas, letras de grafiti y animaciones (las páginas entran deslizándose, las portadas se tuercen al
pasar el ratón, los avisos que te necesitan botan).

- **Día y noche con un clic:** el botón «Modo noche» / «Modo día» de la barra lateral cambia el tema al
  momento. Hasta que lo usas, CloudSave sigue el tema del sistema; también puedes elegirlo en Ajustes →
  «Apariencia».
- **Tarjeta de memoria:** abajo en la barra lateral hay una tarjeta con una pantallita que enseña, cada
  8 segundos, cuántas partidas están al día, tu juego principal del backlog con sus horas y un reloj.
  Haz clic en la pantalla o pulsa **A** (siguiente) o **B** (anterior) para cambiar de pantalla. El
  piloto se pone verde y parpadea cuando todo está sincronizado.

## Dónde guarda las partidas mi juego

Cada juego guarda sus partidas en un sitio distinto. Al añadir un juego, CloudSave busca su carpeta en
el [manifiesto de Ludusavi](https://github.com/mtkennerly/ludusavi-manifest), hecho con los datos de
[PCGamingWiki](https://www.pcgamingwiki.com/): si ya existe en tu PC la rellena sola, y si no, te dice
dónde suele estar. Si el juego no aparece, búscalo en PCGamingWiki y mira el apartado
**«Save game data location»**.

Los sitios más habituales:

| Sistema | Carpetas habituales |
|---|---|
| Windows | `%USERPROFILE%\Saved Games\…`, `%USERPROFILE%\Documents\My Games\…`, `%APPDATA%\…`, `%LOCALAPPDATA%\…`, `%USERPROFILE%\AppData\LocalLow\…` |
| Linux (juegos nativos) | `~/.local/share/…`, `~/.config/…`, `~/.config/unity3d/…` |
| Linux (Steam con Proton) | `~/.local/share/Steam/steamapps/compatdata/<AppID>/pfx/drive_c/users/steamuser/…` y, dentro, la misma ruta que en Windows (`AppData/Roaming`, `Documents`, …) |

- El `<AppID>` de Steam es el número que aparece en la dirección de la tienda del juego.
- Con Steam instalado como Flatpak, la ruta empieza por `~/.var/app/com.valvesoftware.Steam/.local/share/Steam`.
- Puedes escribir `~` para tu carpeta personal y variables como `%APPDATA%`.

**Elige la carpeta de ese juego, no una general.** Al descargar, CloudSave sustituye todo lo que hay en
esa carpeta por la copia de la nube. Por eso no deja elegir carpetas como la carpeta personal,
Documentos o un prefijo de Wine entero.

## Consejos

- **Cierra el juego antes de sincronizar.** Si sincronizas con el juego abierto, puede guardar a mitad
  de la copia o sobrescribir la partida que acabas de descargar.
- **No juegues al mismo juego en dos PCs a la vez.** Tendrías un conflicto y habría que elegir una de
  las dos partidas.
- **Si el juego ya tiene guardado en la nube** (Steam Cloud, por ejemplo), no hace falta añadirlo a
  CloudSave. Si los usas a la vez, los dos pueden intentar restaurar partidas distintas.

## Privacidad

- CloudSave solo puede ver los archivos que crea él mismo en tu Drive. No ve el resto de tus archivos.
- Tus partidas solo van a tu cuenta de Google. Nadie más las recibe, tampoco el autor de CloudSave.
- La sesión de Google se guarda en tu PC y solo la puede leer tu usuario.
- Al abrirse, CloudSave mira en GitHub si hay una versión nueva y te avisa. Solo la descarga e
  instala si tú lo confirmas (en Mac se abre la página de descarga), y puedes desactivar el aviso en
  Ajustes → «Versiones nuevas».
- Para encontrar la carpeta de partidas, descarga de GitHub la lista pública de Ludusavi (una vez por
  semana como mucho). La búsqueda se hace en tu PC: no envía el nombre del juego.
- Solo si pones tu cuenta de RetroAchievements, CloudSave le envía tu usuario, tu clave de la API web y
  el número del juego para leer tus logros. La clave se guarda en tu PC y solo la puede leer tu usuario.
- Para quitarle el acceso: Ajustes → «Cerrar sesión», o desde
  [los permisos de tu cuenta de Google](https://myaccount.google.com/permissions).

Más detalles en la [política de privacidad](https://musbeldeveloper.github.io/CloudSave/privacidad.html).
Cómo se construyen y firman las versiones: [Code signing policy (política de firma)](https://musbeldeveloper.github.io/CloudSave/firma.html).

## Problemas frecuentes

**No se abre el navegador al conectar Drive.** Usa «Copiar enlace» en el aviso y pégalo en tu navegador.

**«La carpeta de partidas es de otro sistema».** Ese juego se añadió con una ruta de Windows y estás
en Linux, o al revés. Edita el juego y elige su carpeta en este PC.

**«Es una carpeta general, no la de un juego».** Has elegido una carpeta que contiene mucho más que
partidas. Elige la subcarpeta concreta del juego.

**No salen portadas ni sugerencias.** Las da [IGDB](https://www.igdb.com/). Si IGDB no responde, puedes
escribir el nombre a mano y la sincronización funciona igual.

**La AppImage no se abre en Linux.** Prueba a abrirla desde una terminal para ver el error. Si dice que
falta FUSE, ábrela con `./CloudSave-*.AppImage --appimage-extract-and-run`.

**Ver qué hace el servicio en segundo plano.** En Linux:
`journalctl --user -u cloudsave -f`. En Windows: `%LOCALAPPDATA%\CloudSave\worker.log`.

¿Otro problema? [Abre una incidencia](https://github.com/MusbelDeveloper/CloudSave/issues).

## Desinstalar

1. En Ajustes, desactiva «Sincronizar en segundo plano».
2. **Windows:** Configuración → Aplicaciones → CloudSave → Desinstalar.
   **Linux:** borra el archivo `.AppImage`.
   **macOS:** borra `CloudSave.app` de Aplicaciones.
3. Si quieres borrar también tus datos de este PC:

   | | Linux | Windows | macOS |
   |---|---|---|---|
   | Configuración y sesión | `~/.config/CloudSave` | `%APPDATA%\CloudSave` | `~/Library/Application Support/CloudSave` |
   | Lista de juegos y copias locales | `~/.local/share/CloudSave` | `%LOCALAPPDATA%\CloudSave` | `~/Library/Application Support/CloudSave` |
   | Portadas | `~/.cache/CloudSave` | `%LOCALAPPDATA%\CloudSave\cache` | `~/.cache/CloudSave` |

Tus partidas en Google Drive siguen en la carpeta `CloudSave` hasta que la borres.

## Para desarrolladores

Cómo compilar, la estructura del código y cómo publicar una versión: [DESARROLLO.md](DESARROLLO.md).

## Licencia

CloudSave es software libre con licencia [MIT](LICENSE): puedes usarlo, copiarlo, modificarlo y
distribuirlo, también en otros proyectos, siempre que mantengas el aviso de copyright y la licencia.

Las fuentes incluidas tienen su propia licencia libre, junto a ellas en
`src/CloudSave.Desktop/Assets/Fonts`: Permanent Marker (Apache 2.0), Bungee y VT323 (SIL OFL 1.1).
Los iconos están adaptados de [Lucide](https://lucide.dev) (ISC).
