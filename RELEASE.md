# Publicación y distribución

Este documento describe cómo generar y verificar artefactos de Lector
Inteligente. No se publica ningún binario desde el repositorio: los artefactos
locales están ignorados por Git (`bin/`, `obj/`, instalador en la raíz).

## Requisitos

- .NET SDK 10.0.404 (fijado en `global.json`) y workloads `maui-windows` /
  `maui-android` para compilar las apps.
- Inno Setup 6 (`ISCC.exe`) solo para generar el instalador de Windows.
- Certificado Authenticode y `signtool.exe` (Windows SDK) solo si se firma.
- JDK 17 y Android SDK 36 para compilar el APK/AAB (`keytool`, `jarsigner`,
  `apksigner` incluidos).

## Windows (app e instalador)

La app es *unpackaged* y lleva el Windows App SDK embebido
(`WindowsAppSDKSelfContained=true`); la publicación del instalador es
autocontenida en .NET. El mínimo de sistema es **Windows 10 build 19041** tanto
en `SupportedOSPlatformVersion` de `Lector.App.csproj` como en
`MinVersion=10.0.19041` de `installer/LectorInteligente.iss`.

Pasos verificables:

1. Ejecuta la verificación completa y los guards:

   ```powershell
   powershell -File scripts/verificar.ps1
   ```

2. Revisa dependencias vulnerables y confirma que la prueba de regresión de
   SQLite 3.54.1 pasa:

   ```powershell
   powershell -File scripts/comprobar-vulnerabilidades.ps1
   dotnet test tests/Lector.Infrastructure.Tests/Lector.Infrastructure.Tests.csproj --filter FullyQualifiedName~EncryptedStore
   ```

3. Publica, genera el instalador y la huella SHA-256:

   ```powershell
   powershell -File scripts/publicar-windows.ps1 -BuildInstaller
   ```

   El script ejecuta `dotnet publish` de `src/Lector.App` para
   `net10.0-windows10.0.19041.0` con `--self-contained true
   -p:WindowsPackageType=None` (sin `-r win-x64` global, que rompe la
   restauración multi-TFM). Genera `LectorInteligente_Setup.exe` en la raíz y
   `LectorInteligente_Setup.exe.sha256` junto a él. El instalador incluye solo
   los archivos publicados (excluye `.pdb`).

4. Firma si hay certificado (después se calcula la huella; firmar después la
   invalidaría):

   ```powershell
   powershell -File scripts/publicar-windows.ps1 -BuildInstaller -CertificateThumbprint <huella>
   ```

   El script firma `Lector.App.exe` y el instalador con `signtool.exe`
   (SHA-256 y sello de tiempo). Sin certificado, el artefacto queda sin firmar y
   así debe indicarse en la entrega.

5. Comprueba la integridad:

   ```powershell
   Get-FileHash .\LectorInteligente_Setup.exe -Algorithm SHA256
   Get-Content .\LectorInteligente_Setup.exe.sha256
   ```

## Android (APK y AAB firmados)

La app MAUI (`Lector.App`) publica para `net10.0-android` con firma de release
en un keystore PKCS12 local (RSA 4096, validez de 30 años, alias
`lector-inteligente`). Android exige la **misma firma** en todas las
actualizaciones: el keystore vive en `keystore/` (ignorado por Git) y debe
respaldarse junto con su contraseña **fuera del repositorio**; perder
cualquiera de los dos impide publicar nuevas versiones.

Pasos verificables:

1. Crea el keystore de firma (una sola vez; la contraseña se pide por consola
   y no se guarda en el repo ni en archivos):

   ```powershell
   powershell -File scripts/crear-keystore-android.ps1
   ```

   Genera `keystore/lector-inteligente.keystore`. Con `-KeystorePath`,
   `-KeyAlias`, `-ValidityDays` y `-DName` se personaliza. El script se niega a
   sobrescribir un keystore existente salvo `-Force`, porque reemplazar la
   clave inutiliza las actualizaciones ya publicadas.

2. Revisa dependencias vulnerables del TFM Android:

   ```powershell
   powershell -File scripts/comprobar-vulnerabilidades.ps1 -IncludeApp -AppFramework net10.0-android
   ```

3. Publica, firma y verifica:

   ```powershell
   powershell -File scripts/publicar-android.ps1
   ```

   El script restaura en modo bloqueado (`--locked-mode`), publica con
   `-p:AndroidPackageFormats=apk;aab` firmado con el keystore y comprueba la
   firma de forma independiente (`apksigner verify --print-certs` para el APK,
   `jarsigner -verify` para el AAB). Copia a la raíz
   `LectorInteligente-android.apk` y `LectorInteligente-android.aab` con su
   huella SHA-256 en `*.sha256`. Con `-Format Apk` o `-Format Aab` se genera
   un solo artefacto. La contraseña del keystore se pide por consola.

4. Comprueba la integridad:

   ```powershell
   Get-FileHash .\LectorInteligente-android.apk -Algorithm SHA256
   Get-Content .\LectorInteligente-android.apk.sha256
   ```

5. Valida en dispositivo real (R-10, obligatoria antes de repartir):

   ```powershell
   adb install -r .\LectorInteligente-android.apk
   ```

   Con el dispositivo en modo desarrollador (depuración USB), prueba lectura
   de documentos, TTS/audio y el almacén cifrado. El AAB es el formato que
   exige Google Play; para instalación directa usa el APK. No se declara una
   versión de release validada sin instalarla y probarla en un dispositivo
   autorizado.

## Paquete de código fuente

`scripts/empaquetar.ps1` genera el ZIP de fuentes desde una carpeta temporal de
staging con una lista positiva (`src`, `tests`, `docs`, `installer`, `scripts`,
`.github` y archivos de configuración de la raíz). Excluye `.git`, `.vs`,
`bin`, `obj`, `TestResults`, `tests/artifacts`, logs, publicaciones,
instaladores, APK/AAB/MSIX y bins. Antes de entregar el ZIP comprueba patrones
de secretos, inspecciona las entradas (rutas no permitidas, directorios o
extensiones excluidas, archivos obligatorios y mínimo de 50 archivos) y muestra
el SHA-256:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\empaquetar.ps1 -OutputPath C:\ruta\LectorInteligente-Fuentes.zip
```

Los TRX de `TestResults/` son artefactos de pruebas separados del ZIP: los
recientes están en la raíz de `TestResults/` y los anteriores al 2026-12-18 en
`TestResults/historico-2026-12-06/` (ver `TestResults/LEEME-HISTORICO.txt`).

## Dependencias bloqueadas

Todos los proyectos, incluido `Lector.App` con sus dos TFM MAUI, versionan su
`packages.lock.json` y se restauran con `--locked-mode`:

```powershell
dotnet restore src/Lector.App/Lector.App.csproj --locked-mode
# Lector.App se consulta por cada TFM restaurado (o con -OnlyApp en los trabajos MAUI de CI):
powershell -File scripts/comprobar-vulnerabilidades.ps1 -IncludeApp -AppFramework net10.0-windows10.0.19041.0
powershell -File scripts/comprobar-vulnerabilidades.ps1 -IncludeApp -AppFramework net10.0-android
```

## Lista de comprobación antes de entregar

- [ ] `scripts/verificar.ps1` termina sin errores y `scripts/comprobar-capas.ps1`
      devuelve 0.
- [ ] Las suites afectadas pasan; no se eliminó ninguna prueba previa.
- [ ] `scripts/comprobar-vulnerabilidades.ps1` termina sin avisos sin justificar.
- [ ] El instalador tiene `MinVersion=10.0.19041` y la app declara
      `SupportedOSPlatformVersion` 10.0.19041.0.
- [ ] Si se firma, la huella SHA-256 se calculó **después** de firmar.
- [ ] Si se entrega Android: el keystore y su contraseña están respaldados
      fuera del repositorio y el artefacto (`apksigner`/`jarsigner`) verifica
      la firma de `lector-inteligente`.
- [ ] Si se entrega Android: el APK se instaló en un dispositivo autorizado y
      se probaron lectura, TTS/audio y almacén cifrado (R-10).
- [ ] El artefacto se probó en un Windows 10.0.19041+ (la ventana MAUI pinta y
      arranca sin `DOTNET_ROOT`).
- [ ] Se documentan límites reales (Android sin dispositivo, evaluación
      perceptual pendiente) en las notas de la entrega.
