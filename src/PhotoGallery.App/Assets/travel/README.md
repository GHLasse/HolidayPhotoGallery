# Travel animation page

`travel.html` is the plane travel animation (proof of concept). It runs in a WebView2 and needs no network.

- `maplibre-gl.mjs`, `maplibre-gl-shared.mjs`, `maplibre-gl-worker.mjs`, `maplibre-gl.css`: MapLibre GL JS 6.1.0 (BSD 3-Clause), the globe and the camera.
- `three.module.min.js`: three.js r160 (MIT), the plane, the arc and the pins.
- `land.json`: countries of Natural Earth 1:110m (public domain) through the `world-atlas` package (ISC), cut to the borders and coasts the page draws.

All of it is a pure function of the time `t` (0 to 1): `window.travel.setTime(t)` always gives the same picture.

In slideshow mode (`?mode=slide`, driven by `window.A.prepare/go/finish`) the app shows the page transparent over the slideshow for the travel move between two photos taken far apart: the photo shrinks into a pinned photo on the globe and into its pin, the plane flies, the next photo grows out of its pin. The colours come from the app's theme (`?theme=` or `prepare`).
