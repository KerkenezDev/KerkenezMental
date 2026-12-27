# KerkenezMental Theme Tokens & Layout Contract

All visual colors, gradients, typography sizes, corner radii, and animation timings live strictly in [`src/KerkenezMental.UI/Themes/MentalThemeTokens.xaml`](../src/KerkenezMental.UI/Themes/MentalThemeTokens.xaml). Individual views (`MainWindow.xaml`, `Views/*.xaml`, `Dialogs/*.xaml`) contain **zero hardcoded hex colors**, enforced by `ThemeAndLocalizationTests`.

When migrating to the upcoming unified **Kerkenez Theme Engine**, swap only `MentalThemeTokens.xaml` (keeping the resource key names below).

## Layout Contract (Soft 3-Zone Shell)

1. **Left Collapsible Sidebar (`216px` expanded / `52px` collapsed):** Hamburger toggle, `Mental Health`, `Reflections`, and pinned-bottom `Settings`.
2. **Center Stage:** Distraction-free canvas (`MentalHealthView`), archive reader (`ReflectionsView`), or grouped settings (`SettingsView`).
3. **Right Contextual Zone (`272px` on `MentalHealthView`):** Softly integrated `Reflect` dropdown (with subtle breathing opacity pulse when overdue), toggleable 30-day Rhythm Strip, and toggleable Latest Reflection Takeaway card.

## Token Map

### Core Palette Colors & Brushes
| Brush Key | Color Key | Default Value | Role |
| :--- | :--- | :--- | :--- |
| `MentalBackdropBrush` | `MentalBgWarmPlumColor`, `MentalBgMidColor`, `MentalBgDeepColor` | `#3A1C46` → `#1E122B` → `#130D1E` | Ambient full-window gradient (Kerkenez Music aesthetic) |
| `MentalBgDeepBrush` | `MentalBgDeepColor` | `#130D1E` | Deep plum base / dialog window fallback |
| `MentalSurfaceSidebarBrush` | `MentalSurfaceSidebarColor` | `#55140D20` | Left sidebar translucent surface |
| `MentalSurfaceCardBrush` | `MentalSurfaceCardColor` | `#3A251636` | Contextual cards & settings sections |
| `MentalSurfaceCardHoverBrush` | `MentalSurfaceCardHoverColor` | `#54341F4A` | Hover state for cards & nav items |
| `MentalSurfaceInputBrush` | `MentalSurfaceInputColor` | `#70140D20` | Writing canvas & input surfaces |
| `MentalSurfacePopupBrush` | `MentalSurfacePopupColor` | `#F21C1129` | Reflect dropdown popup surface |
| `MentalSurfaceBannerBrush` | `MentalSurfaceBannerColor` | `#5C351B48` | First-run disclaimer & opt-in engine install banners |
| `MentalSurfaceTitleBarBrush` | `MentalSurfaceTitleBarColor` | `#45120C1C` | Custom WindowChrome titlebar strip |
| `MentalBorderHairlineBrush` | `MentalBorderHairlineColor` | `#33B690D8` | Soft panel & card separators |
| `MentalBorderStrongBrush` | `MentalBorderStrongColor` | `#66A876D6` | Focused input / active hover outline |
| `MentalAccentBrush` | `MentalAccentColor` | `#A76CE0` | Primary interactive actions (`Seal`, `Reflect`) |
| `MentalAccentHoverBrush` | `MentalAccentHoverColor` | `#BA86EB` | Hover state for primary buttons |
| `MentalAccentPressedBrush` | `MentalAccentPressedColor` | `#8E52C9` | Pressed state for primary buttons |
| `MentalAccentSoftBrush` | `MentalAccentSoftColor` | `#33A76CE0` | Selected nav pill & caption hover |
| `MentalTextPrimaryBrush` | `MentalTextPrimaryColor` | `#F4EEF9` | Primary headings & canvas text |
| `MentalTextSecondaryBrush` | `MentalTextSecondaryColor` | `#C3B2D4` | Supporting labels & body prose |
| `MentalTextMutedBrush` | `MentalTextMutedColor` | `#8F7CA4` | Whispers, captions & hints |
| `MentalTextOnAccentBrush` | `MentalTextOnAccentColor` | `#FFFFFF` | Text on accent / danger hover buttons |
| `MentalSuccessBrush` | `MentalSuccessColor` | `#81D4A5` | Positive status & confirmation whisper |
| `MentalWarningBrush` | `MentalWarningColor` | `#F0BC74` | Non-blocking warning (e.g., overdue/failed count) |
| `MentalDangerBrush` | `MentalDangerColor` | `#E57E8B` | Destructive text / error notices |
| `MentalDangerHoverBrush` | `MentalDangerHoverColor` | `#D64D5E` | Close button hover fill |
| `MentalRhythmCalmBrush` | `MentalRhythmCalmColor` | `#88C9A4` | Abstract calm cadence dot |
| `MentalRhythmNeutralBrush` | `MentalRhythmNeutralColor` | `#A48DC2` | Abstract neutral cadence dot |
| `MentalRhythmTenseBrush` | `MentalRhythmTenseColor` | `#D98AA8` | Abstract tense cadence dot |
| `MentalRhythmEmptyBrush` | `MentalRhythmEmptyColor` | `#26B690D8` | Day without evaluated entry |

### Typography, Radii & Animation
- **Font:** `MentalFontFamily` (`Segoe UI`)
- **Sizes:** `MentalFontCaption` (`11.5`), `MentalFontBody` (`13.5`), `MentalFontCanvas` (`15.5`), `MentalFontSubtitle` (`16`), `MentalFontTitle` (`22`)
- **Radii:** `MentalRadiusSmall` (`6`), `MentalRadiusMedium` (`10`), `MentalRadiusLarge` (`14`)
- **Timings:** `MentalAnimFast` (`0.16s`), `MentalAnimCalm` (`0.35s`), `MentalAnimBreathing` (`2.4s`)
