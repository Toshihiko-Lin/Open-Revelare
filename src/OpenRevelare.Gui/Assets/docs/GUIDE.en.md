# OpenRevelare 2.0 User guide

For a new negative roll, follow **Film Calibration → Print / Grade → Export**. New rolls use DiV3 v7. Once you have reliable film base and highlight measurements for the roll, choose Standard, Cinema DI or Darkroom on the top bar. You can switch freely because all three use the same prepared negative and save their own rendering and finishing settings. A change to the physical calibration affects all three.

Existing v1 and v2 projects reopen with their original pipelines. Before migrating, use File → Project management → Save a copy of the project… to keep a reference. When prompted, choose Migrate to DI v3… and confirm the new render. Compare middle grey, highlights, the effect of older LUTs and the crop against your copy before continuing. Older DI projects can keep Classic or upgrade separately to ACES 2. Slides still use manual viewing adjustments.

## 1. Input routes and capture

### 1.1 Camera copying

- **Path B, White light (default)**　Shoot one RAW per frame over a white light panel. Setting the camera’s white balance against the panel makes the histogram easier to read. OpenRevelare decodes negatives with UniWB, so the camera setting won’t affect inversion.
- **Path A, RGB light**　Keep the panel, lens, aperture, ISO and operating mode fixed. With the film removed, light each lamp in turn to make three evenly lit RAW references, one red, one green and one blue. Put the film back and shoot each frame once with all three lamps on. Repeat the reference shots if you change the lamps or their balance.

Keep the film flat and parallel to the sensor, shield it from stray light and lock exposure and focus manually. With the film out, aim for a histogram close to the right edge without clipping any channel. Leave some film edge in each shot and take an extra shot of the leader that includes both clear base and a dark, exposed patch. OpenRevelare can’t decode Nikon HE / HE★ compressed NEFs directly, so use lossless compression or convert them to 16-bit TIFF in compatible software first.

| Area on the negative | What it represents and where to sample |
|---|---|
| Unexposed translucent orange rebate | Shadow endpoint and base sample |
| Dark, dense area with more exposure | For highlights, choose a neutral patch with a measurable signal |
| Perforation or bare panel | Light source, unsuitable as film base |

### 1.2 Scans and slides

Scan negatives in transparency mode so the scan still looks like a negative. Turn off automatic inversion, per-frame gain, sharpening and automatic colour enhancement. Where possible, save a 16-bit TIFF with the correct ICC profile. You can also use supported RGB, LinearRaw or RGBI scanner DNGs and 8-bit JPEG, BMP or PNG files. Keep the high-bit-depth originals, since stretching the tones during inversion can reveal banding in 8-bit scans.

On import, choose Color positive or B&W Slide and start with the as-shot white balance. To replace it, choose Sample light source and select an even, unclipped area of the panel or the inside of a sprocket hole. You can revert with Use camera WB. Viewing brightness adjusts linear exposure. If blacks look grey, sample a dark, unexposed film edge in Viewing tone map to reduce the haze while preserving RGB ratios. You can clear this base reference separately.

## 2. Device and color calibration center

Open Settings → Device calibration… or choose Calibration center… in the import window. A capture profile describes how your rig measures transmitted light. A system chart profile describes the colour response of the film and device together. Once you’ve saved a profile, select it and the capture calibration mode on import. Recording the details alone leaves pixel values unchanged.

### 2.1 Copy rig and preflight

1. Create a profile for the correction you need and record the device, light source and camera settings. For dark frames, cap the lens and use the same exposure and ISO as for the film. For open-gate frames, remove the film without changing the light or optics. Stacking reduces noise. Auto averages two shots and takes the median of three or more.
2. Dark/open correction uses the open-gate signal minus the dark signal as its denominator. If you only need to correct uneven illumination, choose an LCC flat. For Path A, register the three single-colour RAWs as well. To avoid correcting twice, use the original RAWs when the profile already supplies a flat.
3. Verify the checksums, device and image dimensions, then check for clipping, bad pixels and enough usable signal. If preflight blocks import, use the first error to decide whether to reshoot a reference, locate a file or switch profiles. After changing a reference, verify it again and test one frame.

### 2.2 ColorChecker Classic 24

Photograph the chart on the same film stock, process it the same way and digitise it on the same rig. In System color calibration (ColorChecker 24), select the matching capture profile and enter the stock, process and light source. Load the training negative as a RAW or TIFF and drag the four corners to the chart’s outer edges. Align the gold TL marker with A1, with the greys along the bottom. Make sure each cyan sampling box stays inside its patch and clear of glare.

Start with the six-parameter fit for the equivalent input primaries. The ten-parameter model also fits a density matrix that preserves neutrals. Ideally, load a second, independently photographed negative for validation and align it separately. Compare the two models using both per-patch and overall ΔE₀₀ results. With one chart, the app trains on 18 patches and marks the six reserved for validation with stars. Save the `FilmSystemProfile` you choose from the results and select it under System color calibration (optional) on import. You still need to measure the endpoints for each roll.

### 2.3 Scanner and input ICC

Choose SilverFast IT8, VueScan IT8, ArgyllCMS or the manufacturer’s calibration. Record whether you used transmission or reflection, along with the target, reference data, scanner settings and an independent validation scan. If the scanner software already converted the colours, mark the scan as converted and record only what the software did. If the processing history is unknown, also choose to record the details only. A second conversion changes the colours, so apply a matching scanner input ICC only after confirming that the device channels are linear, unconverted and pass preflight.

## 3. Import, strip splitting and sprockets

Choose File → New roll… and drag in files or a folder. Before using Add images to this roll…, check that the film type, lighting and capture conditions match the current roll. Keep camera RAWs and scans in separate rolls, each with its own matching flat. For TIFFs, a valid embedded ICC profile takes priority. Otherwise, review the detection details, since bit depth alone can’t tell you the transfer curve. The app flags untagged files it reads as sRGB by default. Check the scanner settings and choose Read as linear for linear output or Keep sRGB for sRGB output.

### 3.1 Three-column strip workbench

1. Choose Film strips → Detect frames and work through the strips on the left. You can leave single-frame images whole. In the centre preview, use the wheel to zoom and drag to pan. Rotating this view only changes how you inspect the strip.
2. On the right, select 135, half-frame or the appropriate 120 format and run detection again. Let the app estimate tilt or set the angle yourself. Check the frame count and drag dividers into the gaps, especially if the strip was divided evenly. Leave a crop margin for later adjustments.
3. Rotate the output by 90° for one frame or apply the rotation to the strip. If the spacing matches, copy the layout to the other strips with the same orientation. Check each strip and undo the change if the dividers don’t line up. If you need separate intermediate files, use More… to save lossless 16-bit TIFFs before confirming import.

After import, right-click a scan or camera RAW thumbnail and choose Split / Re-Split Strip… or Restore Whole Strip. Splitting defines the region each frame uses and leaves the source file intact. Save a project copy before moving boundaries, then check the framing and repairs on affected frames and their virtual copies.

### 3.2 Mask and automatic analysis

The sprocket mask uses the difference in brightness between the bare panel and the film base. Turn on View → Show the sprocket mask and adjust the threshold until the red overlay covers the holes and panel but leaves the base and image clear. If the brightness ranges overlap, crop instead. The first conversion is provisional, so wait for roll analysis to finish before judging it.

## 4. Film Calibration

### 4.1 Densitometer and scope

Open Film Calibration on the top bar to bring up the optical densitometer. Open Details ▾ to check the base, highlight reference, grey card and calibration health. Roll Baseline suits frames captured under consistent conditions. For an unusually exposed or exceptionally dense negative, use Per-Frame to give it a separate calibration. Choose Restore roll baseline to remove that override. Unlock the baseline before making changes. Once you’ve checked the results, choose Lock baseline and then Finish calibration.

- Choose Auto (whole roll) to combine measurements across frames for a common base and highlight, or Auto (this frame) to measure just the current frame. Calibrate each frame independently uses each frame’s crop and mask across the roll. This preserves the framing but can produce colour shifts between frames. Save a copy before recalculating, since this resets the endpoints.
- B&W Negative applies to the whole roll. OpenRevelare converts RGB to luminance before inverting with a single pair of endpoints. You can still anchor exposure with a grey card and use the master curve. Colour white balance, separate RGB printer lights, channel curves and vibrance are disabled, though a colour print stock can still tint the image.

### 4.2 Six absolute density endpoints

Under Density limits you’ll find three pairs of readings, a black endpoint `D_min` and a highlight endpoint `D_max` for each RGB channel. Cast correction changes these same endpoints, so recheck the grey card after resampling white.

1. **Base**　Use Select film base on a clear, even, unexposed area of film, away from sprocket holes, lettering, dust and light leaks. If there’s no clean edge to sample, try Auto Black and check whether the app measured the base or inferred it from the picture.
2. **Highlight**　Look for a dense, neutral patch on the negative that still has a measurable signal. Sample it with Select white point or try Auto White. Since the highlight endpoint is an estimate from the scene, handle extreme exposures one frame at a time.
3. **Cast correction**　Select a grey card photographed in the same light to anchor middle grey at Cineon 470. Without a card, crop out the film edges before trying Smart cast correction (beta). You can undo the result. When judging a cast, take care to keep intentional warmth, such as sunset light, separate from the colour of the film base.

Deep-WB is an optional download. Read and accept its separate CC BY-NC-SA 4.0 non-commercial licence before downloading. If GitHub fails, the app tries Gitee, and you can also choose the mirror first. For offline installation, get `net_awb.onnx` from the `deep-wb-v1` release of openrevelare-models. Verify the file and put it in `models` beside the executable or in the user folder for your system.

- Windows · `%LOCALAPPDATA%\OpenRevelare\models`
- Linux / macOS · `OpenRevelare/models` under `XDG_DATA_HOME`, normally `~/.local/share/OpenRevelare/models`. If `OPENREVELARE_DATA_DIR` is set, use its `models` subfolder.

### 4.3 Lens correction and LCC

In Film Calibration, check any embedded Sony or DNG correction curves, then verify the body, lens and focal length matched by the offline Lensfun database. Apply automatic correction to the current frame or the whole roll, matching each frame separately if needed. Watch straight lines and corners as you adjust residual distortion, vignetting and radius under Manual fine-tuning. Skip any corrections already applied to a scan.

For an LCC flat, remove the film and photograph an evenly lit field with the same optics. Once you’ve loaded or replaced the flat, enable it for the roll. Check the corners for colour casts and excessive brightening from overlapping vignette corrections. Remeasure the endpoints whenever you change the lens, light source, flat or capture correction.

## 5. Standard workflow

### 5.1 Establish neutrality and brightness

Standard (`Modern`) reconstructs scene-linear light from density and applies white balance and exposure before rolling off the highlights. Use the White-balance eyedropper on a neutral object in the scene, then adjust Temperature for warmth and Tint for the balance between magenta and green. This white balance affects only the rendition. Each extra stop of exposure doubles the light entering the rendering stage.

Start with Auto levels or sample representative black and white areas, keeping film edges and specular reflections out of the selection. Use contrast to separate the midtones, then fine-tune the ends with shadows and highlights. Press `J` to check for clipping in the blacks and whites. Lowering exposure can’t bring back texture clipped in the original scan.

### 5.2 Colour, curves and HDR

- In Color balance you can adjust warmth and the magenta/green balance separately for shadows, midtones and highlights. After changing one zone, check its neighbours. You can reset just the zone you’re working on. Saturation changes overall colour intensity, while OKLCh Vibrance takes existing chroma and skin hues into account.
- In Tone curve, adjust brightness with the M master curve and enable hue preservation to limit colour shifts. Use the R, G and B curves for individual channels. Compare neutral objects first, then check skin tones and saturated colours.
- Toggle HDR with the top-bar button or `Ctrl+Shift+H`. In quick settings, the highlight limit ranges from +0.5 to +4 stops and resets to +2.3. SDR and HDR use the same analytic shoulder function and agree below the knee. If your display has limited brightness, check the scopes and the exported file to judge the highlights.
- Leave Film Calibration and Dust Removal to compare edits in Develop. Tap `\` to toggle between before and after, or hold it for a quick comparison. Press `N` to inspect the negative separately and see whether a problem comes from the source or the grade.

## 6. Cinema DI

### 6.1 Serial nodes and timeline

Choose a frame on the horizontal timeline at the bottom. The four nodes on the grading console follow the processing order. Select a node to see its controls, or click its monitor tap to see the image as it leaves that stage. Click again for full output. Taps and bypasses affect the preview, so return to full output before judging the image for export.

| Node | Use |
|---|---|
| 01 Film Cal | This node is required. Edit calibration on the top bar or use the tap to see ungraded Cineon Log. |
| 02 Cineon Grade | Adjust exposure, printer lights and contrast before the LUT. Press `B` to bypass this node. |
| 03 Imaging | Choose digital or print rendering and use the tap to check the image before trim. |
| 04 Output Trim | Refine tone and saturation at the end of the grade. Press `B` to bypass this node. |

### 6.2 Pre-LUT grading

Exposure EV shifts the entire printing-density scale. Drag the two-dimensional printer-light wheel to change the relative RGB points, holding Shift for finer control. Double-click to reset it. Adding 12 points to all three channels is about one stop. Try Neutral picker or Auto lights for a starting point, then adjust Contrast around Cineon 470. Press `L` to compare the original and graded log readings. A log image naturally looks flat, so switch back to the rendered image to judge final colour.

### 6.3 Digital Cinema

New projects use ACES 2. For typical monitors, Modern Display maps 470 to a brighter middle grey. Cinema Reference preserves the original scene exposure, so middle grey looks darker. Switch between them without changing the grade. In an older project you can keep the Classic display rendering transform or compare the results before choosing Upgrade to ACES 2 or Upgrade roll.

A creative LUT takes a display-referred image. On import, check the input, output and any required peak against the author’s specifications, then vary Strength to compare the effect. SDR accepts `Rec709` or `Srgb` input, while HDR uses `Rec2020Pq` for both input and output. The app bypasses a LUT that doesn’t match the current dynamic range. Remove it to see the display transform alone.

### 6.4 Film Print and LUT management

Keep the grade fixed as you scroll through live previews of the current frame in the gallery. You can filter the stocks by name. Each of the eight built-in MIT-licensed stocks has both an SDR and an HDR version. Under the reference projection, all target D65 middle grey at 470 and D65 white at 1023. The HDR versions extend the highlights further.

- Kodak VISION 2383 D65 / Kodak VISION Premier 2393 D65
- Fujifilm Eterna-CP 3513DI D65 / Fujifilm Eterna-CP 3523XD D65
- Kodak 2302 B&W Release Print D65
- Kodak 5383 D65 / Kodak 5384 D65 / Kodak EXR 5386 D65

Choose Import LUT… or go to Settings → Resources & folders → Open LUT folder, add your `.cube` files and choose Refresh LUT list from the same menu. Each subfolder appears as a category. The panel lets you search, create and rename folders, and delete empty ones. Drag user LUTs between folders or use the menu to move or copy them. Keep a copy of any version your projects reference before changing the files.

A print LUT must take full-range Cineon printing density. Check the author’s specification for the output encoding. `Rec709` uses gamma 2.4, `DciP3` uses cinema white and gamma 2.6, `Srgb` uses the sRGB curve and `Rec2020Pq` means BT.2020 PQ. DCI-P3 and Display P3 differ in both white point and transfer curve. If an external print LUT offers only PQ, you’ll need to confirm before deriving SDR. With an SDR-only print, HDR extends the highlights while preserving print chromaticity.

## 7. Darkroom

### 7.1 Enlarger, exposure and paper

The Darkroom workbench models a three-dimensional enlarger and filter head. Start by choosing a paper under Paper & process. There are seven paper responses, including Neutral RA-4, which derives from measured curves. Reflective prints use SDR, and your HDR limit is saved for the other workflows.

- Kodak Endura Premier / Kodak Portra Endura / Kodak Supra Endura
- Kodak Ultra Endura / Kodak Ektacolor Edge / Neutral RA-4
- Ilford MGFB is a multigrade B&W paper. Grade 00 gives the softest contrast, with progressively harder grades from 0 to 5. You can also choose fractional grades, including half steps.

On the F-stop timer, zero stops corresponds to 10 seconds. Add one stop for a darker print at 20 seconds, or subtract one for a lighter print at 5 seconds. With Dichroic YMC, you adjust yellow, magenta and cyan filters in CC units to subtract blue, green and red light respectively. Additive RGB controls the LED channels directly, so adding red light makes the print more cyan. Both heads use the same three channel exposures. Switch between them to compare equivalent settings.

Use Paper Proof to keep the paper’s black level or Display Balanced to bring it closer to screen black. Start with Pre-paper contrast K at 1 to set the contrast of the image reaching the paper. If detail near paper white is hard to see, try linear pre-flash to give the whole sheet a little extra exposure. Increasing the matte finish lifts deep blacks. For B&W you can choose neutral, warm or selenium toning. Final adjustments in Darkroom leave your Standard and Cinema DI grades intact.

### 7.2 Metering and proofs

1. Choose Meter grey and shadow, then draw a box around the grey card and another over a near-black shadow that still shows texture. The paper fit anchors the grey card at 0.18 reflectance and checks the shadow against the chosen fraction of maximum paper density. Resample if you picked the patches in reverse order or either area is too small or noisy.
2. For MGFB, the app can search from soft to hard in half-grade steps. With a fixed grade or colour paper, allow a digital increase in slope K only if you need the extra contrast. Check the proof and how much room you have left in the shadows before applying the fit. Smart filter estimates the cast from a proof before trim and compensates for brightness changes. Review the result carefully if the scene has a strong colour of its own.
3. In Test strip, compare exposures in Strips view or use Same area to see the same detail at each exposure. Grade strip compares MGFB contrast, while H&D curve shows how the paper responds. In the Ring colour proof, keep picking the surrounding swatch you prefer. Press `Enter` to commit those choices as one undoable edit or `Esc` to return to the settings you started with.

### 7.3 Easel, carrier and light table

Set Paper aspect and choose the orientation, then set the border to 0%, 3%, 6% or 10%. The default is 3%. Zoom and pan inside the easel or drag near an edge to fine-tune rotation. The easel guide stays visible even at 0% and appears only in the preview. To keep the white border in the exported image, also select Include paper base border at export.

Use the carrier at the bottom to change frames one at a time. To compare frames, open Light table and switch between negatives and positive proofs on the backlit workspace. Move with the arrow keys, turn pages with `PageUp` and `PageDown`, and check frames with `Space`. Press `Enter` to load the current frame or `Esc` to return to the enlarger. See section 10 for exporting contact sheets.

## 8. Dust Removal and Crop & Geometry

Open Dust or Crop and drag the toolbox by its title bar to move it out of the way. Choose Detach window to move it to a second display and Dock back to return it. In Cinema DI you can arrange tools beside the viewer. In Darkroom you do most of the cropping on the easel, with a compact panel for the remaining controls.

### 8.1 Automatic and infrared detection

OpenRevelare stores repairs in source coordinates and applies them before inversion. At 100% zoom, inspect the mask over the areas flagged by automatic detection. Use Paint to add missed spots and Restore to erase false positives. Hold `K` to check the original detail before applying the repairs. To keep your manual repairs, choose Clear automatic detection. Clear all including manual edits removes every repair.

- **PURE Neg**　In Auto detect, review the credits and licence before downloading the components and model from GitHub or Gitee. Adjust sensitivity for dust, hair, fibres and scratches, taking account of whether the marks are light or dark. Check eyes, lettering, grain and fine lines first so you don’t lose real detail.
- **Infrared**　Use a VueScan RGBI DNG or a multipage TIFF with an RGB image and a separate 16-bit greyscale IR page at a compatible scale. An ordinary alpha channel can’t substitute for IR. If the silver image or an unsuitable film causes widespread false detections, switch to manual or AI repair.
- **Privacy**　If you want to keep local samples, select Training data and licenses… → Retain training samples after applying repairs. You can set the folder and storage limit in storage settings. After running PURE Neg and reviewing the results, choose Export samples… in the same panel to save selected photos as a training pack. The pack stays local unless you share it. Check the contents and your rights to the images before sharing.

### 8.2 Manual healing and scratches

Click a dust spot or drag along a scratch. Use `[` or `]` to set the brush radius just larger than the defect, then adjust feathering with `Shift+[` or `Shift+]` and set the opacity. If the automatic sample looks wrong, use `Alt+Click` to pick a clean source area. Press `A` to toggle Visualize Spots and adjust the threshold as needed. Markers are hidden by default. Press `H` to show them, select a spot with `Ctrl+Click` and remove it with `Delete` or `Backspace`.

### 8.3 Crop & Geometry

Make any 90° rotations or horizontal or vertical flips first. To straighten the frame, choose Level horizontal or Level vertical and drag along a reference line. Crop freely or choose a format such as 135 full frame, half-frame, XPan, 645, 6×6, 6×7, 6×9 or 6×12. Drag an edge or corner to resize the crop, or drag inside to move it. For a regular crop, press `Enter` to commit or `Esc` to discard the draft.

For full frames, expand 135 frame detection and choose Image only · 3:2 or With perforations · 35:37. Try the current frame first, then run detection on a selection or the whole roll so the app can cross-check positions across frames. Inspect each border and restore the previous crop if detection went astray. If the frames share an orientation but differ in composition, use only Sync rotation / flip / straighten. Add Sync crop when you want identical framing.

## 9. Roll operations, navigation and scopes

### 9.1 Library and frame management

Press `G` to open the library wall in grid or list view. Search by roll name, number, film stock or camera, or expand the filters and change the sort direction. Right-click a roll and choose Roll info… to record the format, camera, stock, ISO, EI, roll number, lab, process, date, location and notes for searches and contact sheets. You can locate a project again if it moves. To register existing `.ncproj` files in a folder and its subfolders, choose File → Project management → Scan a folder into the library… from the menu.

Press `D` to return to the roll. Choose frames in the Standard filmstrip, the horizontal DI timeline or the Darkroom carrier and light table. Drag thumbnails to rearrange the filmstrip, or sort by filename to restore that order. A virtual copy starts with the current settings and crop and shares the source file. Removing the original frame from the roll removes its copies too. Undo restores them all, and the source file stays on disk.

### 9.2 Copying settings, selecting frames and syncing

Click a thumbnail to view a frame and use checkboxes to choose batch targets. Ctrl-click toggles one checkbox. Shift-click replaces the selection with the range from your last ordinary click or Ctrl-click to the frame you just clicked. To add that range to the existing selection, Ctrl+Shift-click instead. Sliders affect only the current frame. `Ctrl+C` copies from the active calibration or finishing panel and `Ctrl+V` pastes to the current frame. For a batch, go to the source frame, review Edit → Choose colour sync items… and apply your choices to the checked frames or the whole roll.

You can sync just the density endpoints, Standard adjustments, DI grade or print stock settings. Paper and surface settings copy separately from enlarger settings, which include K. Sync orientation, crop and the sprocket mask separately. If a target frame is unavailable, restore its source file before trying again. Resetting a frame’s finishing adjustments preserves calibration, crop, strip divisions and dust repairs.

### 9.3 Zoom, loupe and panes

Use the wheel to zoom around the pointer or press `Z` to switch between fitting the image and inspecting a detail. For a closer look at the centre, press `Ctrl+1` for 100% or `Ctrl+2` for 200%. Press `F` to fit the image again. Hold `Space` and drag to pan. Hold `Alt` for a temporary loupe or use the button to pin it. While the loupe is open, the wheel changes its diameter and Shift-wheel changes magnification.

Drag a grip to resize the filmstrip, inspector, scopes, strip splitter or proof pane. Once a grip has focus you can also use the corresponding arrow keys. To reset it, double-click the grip or press `Enter` while it has focus. To fine-tune a slider in Develop, leave sampling mode, hover over the slider and press Left or Right.

### 9.4 Scopes and diagnostics

| Tool | What to inspect |
|---|---|
| Histogram | If values pile up at either end, press `J` to locate clipping in the image and adjust the upper and lower thresholds. |
| Waveform | Follow the picture from left to right to see how brightness varies and where it reaches either extreme. |
| RGB Parade | Compare channel heights in the same area to check neutrals and spot clipping in a single channel. |
| Vectorscope | Check hue and saturation, switching to 2× for subtle colours. The skin-tone line is only a guide to direction. |

Enlarge the scope and compare the readings for the negative (`N`), log image (`L`) and finished picture. If colours look wrong, open Help → Diagnostics → View diagnostics… to check decoding, input characterisation, output and the display path. Review any diagnostic information you copy before sharing it.

## 10. Export, contact sheets and preferences

### 10.1 Finished files and handoffs

In the main window, choose the roll’s rendering space (sRGB, Display P3 or Adobe RGB) and dynamic range, then press `Ctrl+E` to export a test frame. Finished files include the rendering and trim from the selected workflow. Keep the embedded ICC profile for SDR JPEG and TIFF unless the output matches sRGB exactly. DNG uses a colour matrix. For HDR, check the base gamut and encoding as well.

| Purpose | Format and processing included |
|---|---|
| Finished image | SDR uses 8-bit JPEG or 16-bit TIFF. HDR TIFF is a 32-bit float linear master. |
| HDR gain-map JPEG | Ordinary viewers show the SDR image. Compatible viewers reconstruct HDR from the gain map. |
| 10-bit HEIC | Single-layer HDR (PQ) stores direct BT.2020 PQ. Adaptive HDR includes SDR base and gain map. |
| External grading DNG | A finished 16-bit linear DNG contains display-referred SDR even for an HDR roll. PhotoLab compatibility is optional. |
| Scene-Linear DNG | For DiV3 negatives, a 32-bit float positive DNG 1.4 preserves scene highlights and omits the print or display look. |
| Cineon Log TIFF | Stores 32-bit float printing density without an ICC profile. The default is the base signal. In Cinema DI, Include printer lights adds the grade without applying the LUT. |
| Scene-Linear TIFF | Slides and legacy v2 projects use 32-bit float ACEScg with an embedded ICC profile and skip finishing adjustments. |

Adaptive exports from the new Digital Cinema workflow and native HDR prints use Matched Base v2 to preserve the HDR master’s chromaticity as closely as possible. A separate SDR export generates its own reference and can look different from the adaptive file’s base. Set your grading software to read the signal type you exported, and keep the originals and project for your archive.

### 10.2 Sizing, capture details and retry

Depending on the format, you can set quality, compression and long-edge size and decide whether to allow enlargement. For ordinary SDR images you can sharpen luminance at the final size. Check at 100%, since this also brings out grain. Try `{Original}` or `{Roll}_{Film}_{Seq}` and inspect the filename preview. If a file already exists, choose a new name, overwrite it or skip it. The app gives duplicates within a batch distinct names automatically.

In the Film capture details drawer, choose a saved camera and lens from the equipment library or enter the make and model. You can sync the camera and lens separately across the roll. Enter ISO, aperture, shutter speed, focal length and capture time per frame, adding author and copyright as needed. Enable film EXIF writing and check the separate option for retaining source EXIF as a record of digitisation.

After exporting with File → Export roll…, review the results for each frame. Even after reopening the same project, you can retry unfinished items in one click from Task centre → View batch export result… using the saved settings and destinations. The app reads the current originals and skips completed items. If the project, LUTs, calibration references or completed files have changed, start a fresh export. The old report remains available for reference. For moving a project, restoring missing files and archiving, see step 5 of First roll.

### 10.3 Archival contact sheet

Choose File → Export contact sheet… to preview the whole roll. Pick light or dark paper and set the aspect ratio to Auto, 1:1, 4:3 or 3:2. Choose landscape or portrait and a resolution of 6, 12 or 24 MP for the entire page. The layout balances the last row to avoid leaving a frame on its own. Fit the page to the window, then zoom to 100% to check numbering and edges. For HDR rolls, you can enable an HDR sheet for this export where available. The preview stays in SDR.

Roll info prints the camera, film, roll number, lab, process, date, location and notes together on the page. These details stay out of EXIF. Closing the window keeps your layout and roll information changes without writing an image file until you export.

### 10.4 Preferences and resources

Press `Ctrl+,` to open preferences. Under General, set the theme, language and import defaults. The display path depends on your operating system and monitor. Windows Advanced Color passes FP16 scRGB to the system, while legacy SDR uses LittleCMS with the monitor ICC profile. macOS uses Metal when available and Linux falls back to SDR. You can check the active path in diagnostics. Changing monitors should leave the exported image unchanged.

- **Performance**　Under memory management, choose Auto, Low memory or High performance for `MemoryProfile` and check the live figures for free memory and runtime caches. Low memory reduces prewarming and concurrency, while High performance allows more cache reuse. Image quality stays the same. Release runtime caches now keeps the current image, edits, undo history and disk caches.
- **GPU acceleration**　Auto checks accuracy and compares processing times on Windows D3D11 or macOS Metal. When practical, it keeps prepared film in GPU memory. If memory runs short, the device is busy or validation fails, processing falls back to the CPU. You can turn acceleration off for troubleshooting. The decode concurrency limit and export scheduling also affect peak memory use.
- **Image processing**　Choose Auto, LibRaw or the Adobe DNG Converter backend if available. FBDD reduces chroma noise before demosaicing. Viewing RAW negatives in camera colours affects only the preview.
- **Storage and add-ons**　Check how much space the DNG conversion cache, library proofs, temporary workspace, capture working copies, training samples and models use. Review the folders and retention policy before clearing caches or unreferenced copies. Back up projects and originals separately.

## 11. Keyboard and modified clicks

Finish editing any text or numbers and return focus to the main window, since dialogs and tools can handle keys first. On macOS, use Command in place of Ctrl for main-window commands.

### 11.1 Files and editing

| Key | Action |
|---|---|
| `Ctrl+N` | New roll |
| `Ctrl+O` | Add images to this roll |
| `Ctrl+E` | Export this frame |
| `Ctrl+Z` | Undo |
| `Ctrl+Y` / `Ctrl+Shift+Z` | Redo |
| `Ctrl+C` / `Ctrl+V` | Develop, copy active panel or paste to current frame |
| `Ctrl+,` | Preferences |
| `Ctrl+Shift+H` | Toggle HDR when available |
| `Ctrl+Shift+T` | Toggle light/dark theme |
| `F10` / `Alt+F` | Open menu when compact menu button is visible |

### 11.2 Viewing and grading

| Key | Action |
|---|---|
| `G` / `D` | Library / return to Develop |
| `F` / `Z` | Fit / toggle inspection near pointer |
| `Ctrl+1` / `Ctrl+2` | Centre at 100% / 200% |
| Hold `Alt` / `Space` | Temporary loupe / drag to pan |
| `\` | In Develop, tap to toggle before and after. Hold for at least 220 ms and release to return to the edited image. Disabled during calibration and dust removal. |
| `N` / `J` | Negative / clipping overlay |
| `L` | Toggle Cineon Log when enabled in Cinema DI or Film Calibration |
| `B` | DI console, bypass or restore eligible selected node 02 or 04 |
| `←` / `→` | Fine-tune the slider under the pointer. When a grip has focus, use the corresponding arrows to resize and `Enter` to reset. |

### 11.3 Tools and dialogs

In the strip splitter, focus the centre preview before using shortcuts to zoom, select frames or delete dividers.

| Key | Action |
|---|---|
| `Ctrl+Click` / `Shift+Click` / `Ctrl+Shift+Click` | Filmstrip, toggle one frame / replace with range / add range |
| `A` / `H` | Manual dust, Visualize Spots / toggle markers |
| Hold `K` | Before dust repair, release for repaired preview |
| `[` / `]` | Decrease / increase brush radius |
| `Shift+[` / `Shift+]` | Decrease / increase feather |
| `Alt+Click` / `Ctrl+Click` | Manual donor / select spot |
| `Delete` / `Backspace` | Remove selected spot |
| `Enter` / `Esc` | Commit / cancel regular crop or Ring |
| `Esc` | Leave active tour, flyout, sampler, meter, tool, calibration or loupe. Leaving calibration keeps edits. |
| `PageUp` / `PageDown` / arrows | Darkroom light table, page / move focus |
| `Space` / `Enter` / `Esc` | Light table, check / load / close |
| `+` / `-` / `0` | Strip splitter, zoom in / out / reset view |
| `←` / `→` with optional `Alt` | Strip splitter, select frame or nudge divider with Alt |
| `Delete` / `Ctrl+Z` / `Esc` | Strip splitter, remove divider / undo / cancel gesture |
