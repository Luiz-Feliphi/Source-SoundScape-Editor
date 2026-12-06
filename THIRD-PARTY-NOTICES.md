# Third-party notices

Soundscape Tool is licensed under the GNU AGPL, version 3 or later (see `LICENSE`). The components below keep their
own licences. It is built on the packages below. Their licences were read from
the NuGet package metadata of the exact versions used.

| Component | Version | Licence | Copyright | Used for |
|---|---|---|---|---|
| Avalonia (+ Desktop, Themes.Fluent) | 11.3.23 | MIT | © The AvaloniaUI Project | User interface |
| Avalonia.Fonts.Inter | 11.3.23 | MIT (package); the Inter typeface is SIL Open Font License 1.1 | © The AvaloniaUI Project; Inter © The Inter Project Authors | UI font |
| Avalonia.AvaloniaEdit | 11.4.1 | MIT | © The AvaloniaUI Project | Text editor |
| CommunityToolkit.Mvvm | 8.4.0 | MIT | © .NET Foundation and Contributors | View models |
| NAudio.Core / NAudio.Wasapi / NAudio.WinMM | 2.2.1 | MIT | © Mark Heath | Audio output, ADPCM decoding |
| NLayer | 3.0.1 | MIT | © Mark Heath and contributors | MP3 decoding |
| SkiaSharp (via Avalonia.Svg.Skia) | 3.116.1 | MIT; native Skia is BSD-3-Clause | © Microsoft Corporation; Skia © Google | Rendering |
| Avalonia.Svg.Skia (+ Svg.Skia, Svg.Model, Svg.Custom) | 11.3.0 / 3.0.2 | MIT | © Wiesław Šoltés | Renders the toolbar's own `.svg` icons |
| HarfBuzzSharp (via Avalonia) | 8.3.1.1 | MIT; native HarfBuzz is "Old MIT" | © Microsoft Corporation; HarfBuzz authors | Text shaping |
| Avalonia.Angle.Windows.Natives (via Avalonia) | — | BSD-3-Clause (ANGLE) | © The ANGLE Project Authors | GPU backend on Windows |
| MicroCom.Runtime (via Avalonia) | 0.11.0 | MIT | © Nikita Tsukanov | Native interop |

Test-only packages (not distributed): xUnit (Apache-2.0), Microsoft.NET.Test.Sdk (MIT), coverlet (MIT),
Avalonia.Headless.XUnit (MIT).

## Reference material (not distributed)

- **Valve Developer Community wiki**: the soundscape format documentation, read to understand behaviour.
- **nillerusr/source-engine** (a public copy of Source engine code): read to learn how the engine interprets
  soundscapes. No code from it is included. The behaviour was re-implemented, and every ported rule is described in
  `docs/engine-behavior.md`.
- **tests/corpus**: soundscape scripts from Valve games and community maps, used only as test data. They belong to
  their authors and are not part of the distributed application.

Source Engine, Half-Life, Team Fortress, Counter-Strike, Portal and Garry's Mod are trademarks of their owners.
Soundscape Tool is not affiliated with or endorsed by Valve Corporation or Facepunch Studios.
