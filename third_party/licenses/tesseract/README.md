# Offline Tesseract language assets

Audited before integration on 2026-11-07. No commercial application was inspected or decompiled. The native libraries were queried only through their documented version APIs; `native-versions.json` is the observed result from the owned probe.

The product uses its own small binding to the public Tesseract C API. NuGet `Tesseract 5.2.0` is a **download-only asset carrier**; only its unchanged `x64/leptonica-1.82.0.dll` and `x64/tesseract50.dll` are included in the worker. The managed Tesseract wrapper, InteropDotNet, System.Reflection.Emit and x86 binaries are not product dependencies. Native API reports Tesseract **5.0.0**, despite the carrier package version being 5.2.0.

## Origin fingerprints

| Asset | SHA256 |
|---|---|
| Tesseract 5.2.0 nupkg | `202D82FC7C7D8384DF7DA57206D5E1F456CCDABD648C46E67CDFAA3A911D4795` |
| leptonica-1.82.0.dll | `DFCB3E6ED0B16BC55BFDBCF53543CFE42A354B87C3E35BD3A95EEBF005D73E76` |
| tesseract50.dll | `DE4D04EC75095374D98F5DD7A60D14D7E2E0F76589DB693ECCF7AE658BE8CB2B` |
| eng.traineddata | `7D4322BD2A7749724879683FC3912CB542F19906C83BCC1A52132556427170B2` |
| deu.traineddata | `19D219BBB6672C869D20A9636C6816A81EB9A71796CB93EBE0CB1530E2CDB22D` |

Native provenance: [fixed carrier source release](https://github.com/charlesw/tesseract/tree/2c993543f7fa66576a8890a6c4ab053c4598aaed), [NuGet package](https://www.nuget.org/packages/Tesseract/5.2.0). These hashes are fingerprints, not an independently verified package signature or reproducible native-build claim.

Language data comes from official [tessdata_fast revision 87416418657359cb625c412a48b6e1d6d41c29bd](https://github.com/tesseract-ocr/tessdata_fast/tree/87416418657359cb625c412a48b6e1d6d41c29bd), unchanged and under its Apache-2.0 `Model-LICENSE`. Models are read locally and are never downloaded by the product. Their source copies live in `third_party/models/tesseract`; builds copy them only into the worker's OCR asset directory.

## Preserved license texts

| Component observed through public APIs | Source / included notice |
|---|---|
| Tesseract 5.0.0 | [Apache-2.0](https://github.com/tesseract-ocr/tesseract/blob/5.0.0/LICENSE), `Tesseract-LICENSE` |
| Leptonica 1.82.0 | [BSD-style license](https://github.com/DanBloomberg/leptonica/blob/1.82.0/leptonica-license.txt), `Leptonica-LICENSE` |
| giflib 5.2.1 | MIT, `giflib-COPYING`; obtained from official `https://git.code.sf.net/p/giflib/code`, tag 5.2.1, commit `52b62de83d5facbbbde042b85bf3f61182e3bebd` |
| libjpeg 6b / libjpeg-turbo 2.1.4 | [BSD/IJG/zlib](https://github.com/libjpeg-turbo/libjpeg-turbo/blob/2.1.4/LICENSE.md), `libjpeg-turbo-LICENSE.md` and `libjpeg-README.ijg` |
| libpng 1.6.37 | [PNG Reference Library License](https://github.com/pnggroup/libpng/blob/v1.6.37/LICENSE), `libpng-LICENSE` |
| libtiff 4.4.0 | [permissive copyright notice](https://gitlab.com/libtiff/libtiff/-/blob/v4.4.0/COPYRIGHT), `libtiff-COPYRIGHT` |
| zlib 1.2.13 | [zlib license](https://github.com/madler/zlib/blob/v1.2.13/LICENSE), `zlib-LICENSE` |

**This software is based in part on the work of the Independent JPEG Group.**

The carrier's [public native-build instructions](https://github.com/charlesw/tesseract/wiki/Compiling-Tesseract-and-Libleptonica-%28using-vcpkg%29) also mention liblzma. Its presence/version is not reported by the observed APIs; `xz-COPYING` from [XZ 5.2.7](https://github.com/tukaani-project/xz/blob/v5.2.7/COPYING) is conservatively retained as a licensing reference, **not** an assertion that this exact XZ version is embedded. It describes liblzma as public domain. No XZ command-line programs, GPL scripts or build tools are distributed. The upstream carrier has no complete pinned native build manifest; this limitation is recorded rather than presenting runtime metadata as a complete software bill of materials.

## Microsoft runtime boundary

The native libraries depend on an installed, compatible Microsoft Visual C++ v14 **x64** runtime. The probe observed MSVCP140/VCRUNTIME140/VCRUNTIME140_1 in its own process. SnapFusion does not copy these system DLLs, bundle a redistributable installer, or install/update it automatically. See [Microsoft's supported runtime page](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist?view=msvc-170). Missing native runtime yields a bounded `RuntimeUnavailable` result; the existing managed Chinese/English provider remains selectable. A clean Windows machine without this runtime still needs explicit testing; successful developer-machine tests do not prove that environment.

Keep this entire license directory with any package containing these assets. Decode user image files through the existing bounded input path; this OCR provider supplies raw RGB memory to Tesseract and does not call the bundled image codecs on user files.
