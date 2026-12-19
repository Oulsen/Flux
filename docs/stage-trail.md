# Stage trail

How `StageSettings.TrailMs` relates to the scene Flux reimplements. The stage's
afterimage is Flux's own: the scene's trail ran to nearly ten seconds and was cut to one
by looking, and the copy count and opacity beside it were reasoned about.

The trail is an afterimage: the last few frames of the spectrum drawn again under the
live one, each fainter, falling to a tenth over `TrailMs` - the threshold
`LightSettings.PulseMs` already names, so the number on the slider is how long the trail
visibly lasts. It is off by default, as the scene shipped its fade.

It departs from the scene on two counts, both settled by looking at the stage:

- The scene smeared pixels - it repainted the background at partial opacity - and an
  8-bit canvas cannot quite fade a faint smear to the background, so its long end left a
  haze of old bars. An afterimage is drawn from the spectrum and is simply not drawn once
  it has run out.
- The scene counted its fade per frame, so one setting trailed twice as long on a 60 Hz
  display as on a 120 Hz one. The afterimage is counted in time.

The trail is screen only. In the scene the canvas was the device and the fade smeared the
LEDs too, but Flux's lights have an envelope of their own, and `LightSettings.PulseMs` is
what decides how long a light trails a beat.
