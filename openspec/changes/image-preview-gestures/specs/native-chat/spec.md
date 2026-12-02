## ADDED Requirements

### Requirement: Interactive bounded image preview
Mobile SHALL recognize supported image signatures in loaded file attachments and
show the common native preview. It SHALL support pinch zoom in/out, bounded pan,
double-tap zoom/fit and clockwise rotation through four 90-degree positions.
Rotation SHALL fit the image; a new image SHALL start fitted and unrotated.
Existing read authority, media bounds, file fallback and draft independence
SHALL remain intact.

#### Scenario: Open a PNG workspace link
- **WHEN** a generic file attachment contains a supported PNG signature
- **THEN** its loaded bytes open in native image preview and explicit external
  export uses its image MIME, without another file read or a server change.
- **AND** JPEG, GIF and WebP signatures receive the same bounded treatment.

#### Scenario: Manipulate an image
- **WHEN** the user pinches, drags, double-taps or rotates the preview
- **THEN** zoom stays between fit and eight times fit, dragging keeps image edges
  within reach, and four clockwise turns restore the original fitted view.

#### Scenario: Filename is misleading or decoding fails
- **WHEN** a file is named PNG but has no supported image signature or cannot decode
- **THEN** it retains the ordinary explicit file-open fallback without becoming
  authority for a new path, network request or conversation command.
