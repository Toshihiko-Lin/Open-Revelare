# OpenRevelare 2.0 · First roll

For your first pass through **Film Calibration → Print / Grade → Export**, choose a roll you copied or scanned under consistent conditions. Look for a frame with detail in both shadows and highlights and something neutral in the scene. Use that frame as your reference through all five steps. OpenRevelare saves your edits in a `.ncproj` project and leaves the originals untouched. For help with individual controls, see User guide. For the maths behind them, see How it works.

## 1. Import one roll

Choose File → New roll… to select your originals and film type. If you plan to use a device profile, save it first under Settings → Device calibration… so you can select it on import.

- Choose Path B for camera RAW files shot over a white light panel. If you used combined narrow-band RGB light, choose Path A. You’ll also need three reference RAWs from the same setup with the film removed, one each under red, green and blue light.
- For scans, keep the image uninverted and use TIFF, scanner DNG or 8-bit JPEG, BMP or PNG. A valid embedded ICC profile takes priority. If OpenRevelare can’t determine how a TIFF was encoded, check the scanner software’s output settings before choosing Keep sRGB or Read as linear.
- If a file contains several frames, open Film strips. Select a strip on the left, check the dividers in the centre and set the format and orientation on the right. After import, you can right-click the thumbnail to split the strip again or restore it whole. This works for both scans and camera RAWs. For negatives, leave automatic roll analysis on.

### Slides and reversal film

Choose Color positive or B&W Slide to skip negative inversion and mask removal. Slides start with the camera’s as-shot white balance. To replace it, choose Sample light source and draw a box over an evenly lit, unclipped part of the panel or inside a sprocket hole. Share the sample only across frames copied under the same light. You can always switch back with Use camera WB. Adjust exposure with Viewing brightness. If the edges still look grey, use Viewing tone map to sample a dark, unexposed edge or a gap between frames. Keep light leaks, the holder and sprocket holes out of the box. You can clear this dark sample separately.

**What to look for**　You should see the filmstrip and the current frame, along with the progress of roll analysis if you imported negatives.

**If something looks off**　Check the error in the status bar and try importing the file it names on its own. Verify the film type and how the app interprets the input. Pair camera RAWs with RAW flat fields and scans with scanner flat fields.

## 2. Wait for analysis and check Film Calibration

If you’re working with slides, finish the viewing adjustments and go straight to step 4. On a negative roll, the first conversion is provisional. Once analysis finishes, open Film Calibration on the top bar. The optical densitometer shows where the film base `D_min` and highlight endpoint `D_max` came from, along with confidence and risk indicators for each. The highlight endpoint is an estimate based on the scene. If the lighting looks uneven, check Lens correction and the LCC flat field here before recalculating.

Start with Roll Baseline and use Per-Frame if an individual negative needs its own calibration. To sample the base by hand, find a clean, even stretch of clear, unexposed film along the edge, away from lettering and sprocket holes. If you photographed a grey card, sample it to set middle grey at Cineon 470. For colour negatives without a card, you can try Deep-WB smart cast correction. Check a few frames before choosing Lock baseline and then Finish calibration.

**What to look for**　You should be able to trust the source of the base reading. On a few representative frames, any overall cast should make sense for the light in the scene.

**If something looks off**　Check the edges of the original, the lighting and the reference files. Running automatic roll calibration again replaces the measured black and white endpoints, so save a project copy before you unlock the baseline and try again.

## 3. Choose a workflow on the top bar and edit

All three workflows use the same calibrated negative, and each keeps its own adjustments. Switch between them on the top bar to compare the results.

- **Standard**　Set white balance and exposure in scene-linear light before refining tone and colour.
- **Cinema DI**　Set the printer lights before the LUT, then choose Digital Cinema for ACES 2 or Film Print to try a print stock. Each of the eight built-in MIT-licensed stocks comes in both SDR and HDR. You can also load your own `.cube`.
- **Darkroom**　Choose one of seven papers and adjust enlarger time and filtration to see how the paper curve shapes a reflective SDR print. Paper Proof shows the black the paper can produce, while Display Balanced brings shadows closer to screen black.

Use Dust Removal to clean up spots and Crop & Geometry to refine the framing. If a toolbox obscures the picture, drag it aside or detach it into a separate window. Make a virtual copy to keep a second version. `Ctrl+C` copies settings from the active panel and `Ctrl+V` applies them to the current frame only. Roll analysis has already established a shared baseline. To share a grade as well, check the sync items and choose whether to apply them to the checked frames or the whole roll.

**What to look for**　As you move through the roll, colour should feel consistent while brighter and darker scenes still look distinct.

**If something looks off**　If you synced the wrong settings or frames, undo the sync straight away and check the source frame, targets and sync items. You can reset the current frame’s finishing adjustments without losing calibration, strip divisions, crop or dust repairs.

## 4. Export the test frame, then the roll

Enter the film capture EXIF in the side drawer, then press `Ctrl+E` to export your test frame to a folder separate from the originals. Open the file in a colour-managed viewer. Once you’ve checked the dimensions, naming, handling of duplicate names and choice of frames, choose File → Export roll… to export the roll. For a single page of proofs, choose File → Export contact sheet… from the menu.

- For finished SDR images, choose JPEG or 16-bit TIFF in sRGB, Display P3 or Adobe RGB, or export a finished 16-bit linear DNG. For HDR, choose gain-map JPEG or 10-bit HEIC with single-layer PQ or Adaptive HDR. Where supported, Matched Base v2 matches the SDR base to the HDR master.
- For further grading, use a 32-bit floating-point file. With DiV3 negatives you can export a scene-linear positive DNG 1.4 or a Cineon printing-density log TIFF, with or without the printer grade. For slides and legacy v2 projects, use scene-linear ACEScg TIFF.

**What to look for**　Once the export finishes, open the file and check that the dimensions, colours and highlight detail match what you expected.

**If something looks off**　Check write permissions, free space and the source files. Even after reopening the same project, you can retry failed and pending items in one click from Task centre → View batch export result… using the saved paths and settings. Completed items are skipped. If the project, references, LUT or completed files have changed, keep the report and start a fresh roll export.

## 5. Reopen, verify recovery and archive

Watch the status bar change from unsaved to saving and finally to saved. Hover over it to see the path and time, or click to retry a failed save. If saving fails as you close the project, the window stays open so you can retry, save a recovery copy or explicitly discard your changes. OpenRevelare saves the project beside the originals when that folder is writable. Otherwise it uses `rolls` in your user configuration directory. OpenRevelare resolves relative paths from the folder containing the `.ncproj` file. Move the whole folder tree together and autosave will keep those relative paths.

Under File → Project management, choose View project dependencies… to check originals, flat fields, Path A references and custom LUTs. The JSON inventory lists local paths without copying the files. To include the files, choose Archive project and originals… and keep the resulting folder intact. It contains a snapshot of the project as it stood when archiving began (`project.ncproj`), copies of the originals and references, and a SHA-256 manifest (`checksums.json`). If a file is missing or changes during the copy, or if archiving stops early, OpenRevelare won’t publish a partial archive.

### Replacing files during editing

OpenRevelare decodes a changed original the next time it reads the file. If the file changes during a read, the app discards the result, so you may still see the last valid preview. Restore or reload the original before sampling or exporting. If you replaced a reference, reload it explicitly and recalibrate, or reopen the project. If you meant to replace an original, check the new file and save the project to update the fingerprint used to locate the file.

**What to look for**　Reopen the project and compare the frame list with the one you saved. Your test frame should still have the same calibration, exposure and composition.

**If something looks off**　Check the project path first. If a reference is missing, OpenRevelare keeps your capture route and LCC choice and blocks export to avoid dropping the correction. Choose Restore project references… in the warning and point it to one folder at a time. New projects match originals by file length and fingerprints sampled from the beginning and end of each file. For older projects, confirm matches by filename. References to flat fields and LUTs update only after validation.
