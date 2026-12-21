# CloudSave para desarrolladores

Cómo compilar CloudSave, cómo está organizado el código y cómo se publica una versión. Para usar la
aplicación, mira el [README](README.md).

## Compilar

Necesitas el [SDK de .NET 8](https://dotnet.microsoft.com/download/dotnet/8.0).

```sh
dotnet build CloudSave.Net8.sln
dotnet test tests/CloudSave.Core.Tests
dotnet run --project src/CloudSave.Desktop                    # interfaz
dotnet run --project src/CloudSave.Desktop -- --worker --once # una sincronización sin interfaz
```

Para que la compilación lleve claves, copia `appsettings.example.json` como `appsettings.json` en la
raíz del repositorio y rellénalo. Ese archivo está en `.gitignore`: **nunca lo subas a git.**
Al compilar, las claves se cifran y se incluyen dentro del propio programa, en lugar de copiar el
archivo junto al ejecutable. Así no se ven a simple vista ni las encuentran los buscadores
automáticos de claves, aunque alguien que investigue el programa podría sacarlas. Si alguien abusa
de la de IGDB, cámbiala en Twitch y actualiza el secreto `CLOUDSAVE_APPSETTINGS`.

## Estructura

| Carpeta | Qué hay |
|---|---|
| `src/CloudSave.Core` | Base de datos (EF Core + SQLite), Google Drive, IGDB y la lógica de sincronización |
| `src/CloudSave.Core/SaveLocations` | Carpeta de partidas propuesta con el [manifiesto de Ludusavi](https://github.com/mtkennerly/ludusavi-manifest) (MIT; datos de PCGamingWiki): se descarga y se guarda un resumen en la caché |
| `src/CloudSave.Worker` | Servicio en segundo plano (`CloudSave --worker`) |
| `src/CloudSave.Desktop` | Interfaz (Avalonia) y punto de entrada del programa; estilos en `Styles/`, fuentes en `Assets/Fonts/` |
| `tests/CloudSave.Core.Tests` | Pruebas (xUnit) |
| `packaging/` | AppImage (`linux/build-appimage.sh`), instalador de Windows (`windows/cloudsave.iss`, Inno Setup) y app de macOS (`macos/build-app.sh`) |
| `docs/` | Web y política de privacidad (GitHub Pages) |

## Interfaz

La interfaz es Avalonia con el tema Fluent y un estilo propio encima:

- **Colores:** [`App.axaml`](src/CloudSave.Desktop/App.axaml) tiene un diccionario para el tema claro
  («día») y otro para el oscuro («noche»), con las mismas claves (`PageBrush`, `OutlineBrush`,
  `HardShadow`, `LcdBrush`…). Usa `{DynamicResource …}` para lo que cambia con el tema; también se
  redefinen ahí los colores de los botones de Fluent (`ButtonBackground`, `AccentButtonBackground`…).
- **Estilos y animaciones:** [`Styles/AppStyles.axaml`](src/CloudSave.Desktop/Styles/AppStyles.axaml),
  por clases (`panel`, `badge`, `page`, `memoryCard`, `lcd`, `orb`…). Las animaciones de entrada van en
  `Style.Animations` de un selector como `.page[IsVisible=True]`, así se repiten cada vez que aparece el
  control.
- **Cuidado con las transformaciones:** un control con una animación de `TranslateTransform`,
  `RotateTransform` o `ScaleTransform` no puede tener además un `RenderTransform` fijo en su estilo
  (p. ej. `rotate(-4deg)`): Avalonia no anima nada y no da error. Pon el giro fijo en el control de fuera.
- **Iconos:** trazos de 24×24 en [`Styles/Icons.axaml`](src/CloudSave.Desktop/Styles/Icons.axaml)
  (adaptados de Lucide, ISC), con `<Path Classes="icon" Data="{StaticResource IconX}" />`.
- **Fuentes:** en `Assets/Fonts`, cada una con su licencia: `TagFont` (Permanent Marker) para títulos,
  `BlockFont` (Bungee) para distintivos y `PixelFont` (VT323) para la pantalla de la tarjeta. Si añades
  una, incluye su licencia y comprueba que permite distribuirla con el programa.
- **Tarjeta de memoria:** [`MemoryCardViewModel`](src/CloudSave.Desktop/ViewModels/MemoryCardViewModel.cs)
  refresca sus tres pantallas cada segundo y pasa a la siguiente cada 8 s.
- **Estilo propio:** está inspirado en la época, pero no usa logotipos, nombres, personajes ni gráficos
  de otras marcas o juegos. Mantenlo así.

## Idiomas

La interfaz está en español, inglés y japonés. El texto en español del código es la clave, y
[`en.json`](src/CloudSave.Core/Localization/en.json) y [`ja.json`](src/CloudSave.Core/Localization/ja.json)
(en `src/CloudSave.Core/Localization/`) tienen su traducción:

- En C#: `L.T("Biblioteca")` o, con valores, `L.T($"Sincronizando {juego}…")`. La clave de esta
  última es `Sincronizando {0}…` (los huecos se numeran en orden).
- En XAML: `Text="{l:T 'Biblioteca'}"`, con `xmlns:l="using:CloudSave.Desktop.Localization"`.
- Escribe frases completas: no juntes trozos traducidos con `+`, porque el orden de las palabras cambia
  entre idiomas.
- `$"…"` tiene que ir directamente dentro de `L.T(...)`. Si pasa antes por una variable o un `?:`, se
  convierte en texto normal y la clave lleva los valores dentro.

Al añadir o cambiar un texto, añade su traducción a `en.json` y a `ja.json`. La prueba
`Every_text_in_the_code_has_a_translation_with_the_same_placeholders` falla, para cada idioma, si falta
alguna, si sobra, si está vacía o si no tiene los mismos `{0}`, `{1}`…

El idioma se elige al arrancar (`L.Use` en `Program.cs`), con el de Ajustes o, si no hay, el del
sistema: español o japonés si el sistema está en uno de ellos, si no inglés. Los registros del servicio en segundo
plano se quedan en español.

## Publicar una versión

El flujo [`.github/workflows/release.yml`](.github/workflows/release.yml) construye la AppImage y el
instalador de Windows:

```sh
git tag v1.0.0
git push origin v1.0.0
```

Al subir la etiqueta, GitHub pasa las pruebas, construye los paquetes con la versión de la etiqueta y
crea la Release. Desde la pestaña Actions también se puede lanzar a mano («Run workflow») para
construirlos sin publicar nada. La app de macOS (Apple Silicon e Intel, firmada solo «ad hoc») se añade a la
Release después de publicarla, para que la espera de una máquina de macOS no bloquee las demás. Las claves se toman del secreto del repositorio `CLOUDSAVE_APPSETTINGS`
(el contenido completo de `appsettings.json`).

Para construir la AppImage en tu equipo: `packaging/linux/build-appimage.sh [versión]`; la app de macOS,
en un Mac: `packaging/macos/build-app.sh [versión] [arm64|x64]`. Dejan el resultado en `dist/`.
