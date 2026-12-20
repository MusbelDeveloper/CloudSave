#!/usr/bin/env bash
# Construye dist/CloudSave-<versión>-macos-<arquitectura>.zip con CloudSave.app (con .NET
# incluido). Hay que ejecutarlo en un Mac (usa sips, iconutil, codesign y ditto).
#
#   packaging/macos/build-app.sh [versión] [arm64|x64]
#
# Las claves de Google/IGDB se toman de appsettings.json en la raíz del repositorio,
# si existe (ver appsettings.example.json). Sin él, la app funciona igual pero cada
# usuario tendrá que poner sus propias claves en Ajustes.
#
# La app va firmada solo «ad hoc» (sin cuenta de desarrollador de Apple): la primera vez
# hay que abrirla con clic derecho → Abrir.
set -euo pipefail

REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
VERSION="${1:-$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$REPO/Directory.Build.props")}"
ARCH="${2:-$( [[ "$(uname -m)" == "arm64" ]] && echo arm64 || echo x64 )}"
[[ "$ARCH" == "arm64" || "$ARCH" == "x64" ]] || { echo "Arquitectura no válida: $ARCH (arm64 o x64)." >&2; exit 1; }
[[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.]+)?$ ]] || { echo "Versión no válida: $VERSION" >&2; exit 1; }

BUILD="$REPO/build/macos-$ARCH"
APP="$BUILD/CloudSave.app"
DIST="$REPO/dist"
OUT="$DIST/CloudSave-$VERSION-macos-$ARCH.zip"

DOTNET="${DOTNET:-$(command -v dotnet || true)}"
[[ -z "$DOTNET" && -x "$HOME/.dotnet/dotnet" ]] && DOTNET="$HOME/.dotnet/dotnet"
[[ -n "$DOTNET" ]] || { echo "No se encuentra 'dotnet' (SDK de .NET 8)." >&2; exit 1; }

if [[ ! -f "$REPO/appsettings.json" ]]; then
    echo "AVISO: no hay appsettings.json en la raíz: la app irá sin claves." >&2
fi

echo "→ Compilando CloudSave $VERSION para macOS ($ARCH)…"
rm -rf "$BUILD"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
"$DOTNET" publish "$REPO/src/CloudSave.Desktop/CloudSave.Desktop.csproj" \
    -c Release -r "osx-$ARCH" --self-contained \
    -p:Version="$VERSION" -p:DebugType=none -p:UseAppHost=true \
    -o "$APP/Contents/MacOS" -nologo -v q

echo "→ Icono…"
ICONSET="$BUILD/cloudsave.iconset"
mkdir -p "$ICONSET"
for size in 16 32 128 256; do
    sips -z "$size" "$size" "$REPO/packaging/linux/cloudsave.png" --out "$ICONSET/icon_${size}x${size}.png" >/dev/null
    double=$((size * 2))
    [[ $double -le 256 ]] || double=256 # el PNG original es de 256 px
    sips -z "$double" "$double" "$REPO/packaging/linux/cloudsave.png" --out "$ICONSET/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil -c icns "$ICONSET" -o "$APP/Contents/Resources/cloudsave.icns"

echo "→ Info.plist…"
SHORT_VERSION="${VERSION%%-*}"
cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>CloudSave</string>
  <key>CFBundleDisplayName</key><string>CloudSave</string>
  <key>CFBundleIdentifier</key><string>io.github.musbeldeveloper.cloudsave</string>
  <key>CFBundleExecutable</key><string>CloudSave</string>
  <key>CFBundleIconFile</key><string>cloudsave</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleVersion</key><string>$VERSION</string>
  <key>CFBundleShortVersionString</key><string>$SHORT_VERSION</string>
  <key>CFBundleInfoDictionaryVersion</key><string>6.0</string>
  <key>CFBundleDevelopmentRegion</key><string>es</string>
  <key>CFBundleLocalizations</key>
  <array><string>es</string><string>en</string><string>ja</string></array>
  <key>LSMinimumSystemVersion</key><string>11.0</string>
  <key>LSApplicationCategoryType</key><string>public.app-category.utilities</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSHumanReadableCopyright</key><string>Copyright (c) 2026 MusbelDeveloper. MIT.</string>
</dict>
</plist>
PLIST
cp "$REPO/LICENSE" "$APP/Contents/Resources/LICENSE"

# Legible y ejecutable por cualquier usuario, sea cual sea el umask de quien la construye
chmod -R a+rX,go-w "$APP"
chmod +x "$APP/Contents/MacOS/CloudSave"

echo "→ Firmando (ad hoc)…"
codesign --force --deep --sign - --timestamp=none "$APP"
codesign --verify --deep --strict "$APP"

mkdir -p "$DIST"
rm -f "$OUT"
ditto -c -k --sequesterRsrc --keepParent "$APP" "$OUT"
echo "✓ $OUT"
