# LumaFrame decoder regression suite

Run the .NET 10 console on Windows x64 from the solution directory. It prints a result for every selected case and exits with code 1 when one or more cases fail. An invalid case filter exits with code 2.

```powershell
dotnet run --project LumaFrame.Tests -c Release
dotnet run --project LumaFrame.Tests -c Release -- APNG
```

The project reads `Fixtures/` from the test output directory. `LUMAFRAME_TEST_TEMP` can point to a scratch directory for the Unicode-path, extension-alias and exclusive-open checks. The build uses the sibling Core project. Use `dotnet build --artifacts-path <scratch-dir> -p:RestoreLockedMode=true` to keep build outputs in scratch while validating the existing dependency locks. Then run the resulting test DLL.

| Cases | Assertions |
| --- | --- |
| JPEG | Progressive JPEG, EXIF orientation 6, oriented dimensions and color placement at native and thumbnail sizes. A separate linear-RGB ICC profile converts `(48, 96, 160)` to about `(120, 165, 208)` in sRGB. |
| PNG | Straight BGRA, 2-bit indexed transparency, 16-bit grayscale, correct alpha at known pixels. |
| APNG | Both default-image layouts, thumbnail poster, finite and infinite play counts, exact frame delays, partial source-over and source replacement, restore-previous and clear-to-transparent disposal, backward seeks. |
| GIF and WebP | Exact animation delays and play counts, finite GIF repeat count plus the first play, GIF without a loop extension or with an infinite loop, transparency, partial-frame blend and disposal. Static lossy and lossless WebP are covered separately. |
| AVIF and HEIC | AVIF/AVIFS sequence colors, exact frame delays and finite and infinite loops, AVIF still straight alpha, HEIC decoded colors and `.heif` alias. |
| BMP, TIFF and ICO | 24-bit BMP row padding and orientation, indexed BMP, lossless TIFF pages of different dimensions and straight alpha, maximum-size ICO variant after two smaller entries, full-size and thumbnail pixels. |
| SVG and image rejection | Local fragment use, alpha, viewBox sizing, isolated unsafe SVG inputs and independently truncated or invalid image containers. |
| Resource handling | Max-edge aspect ratio and no upscaling, exact BGRA buffer size, pre-cancelled tokens for `Open`, `ReadFrame` and `Thumbnail`, recovery after cancellation, Unicode filenames, exclusive access during a document lifetime and after a thumbnail read, rename and reopen. |

For regenerated fixtures, install Pillow and pillow-heif into a Python environment with AVIF encoding enabled. The checked-in binary fixtures were made with Pillow 13.0.0 and pillow-heif 1.9.0. Rebuilding binaries can change encoded bytes or timestamps across codec versions. The assertions use the expected images and frame semantics instead of encoded checksums.

```powershell
python -m pip install Pillow==13.0.0 pillow-heif==1.9.0
python LumaFrame.Tests/generate_fixtures.py
```

`PreviewAssets/` holds the application preview photographs. Their credits and source records are in `PreviewAssets/LICENSE.md`.
