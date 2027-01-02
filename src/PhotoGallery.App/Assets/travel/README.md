# Travel animation page

`travel.html` is the plane travel animation (proof of concept). It runs in a WebView2 and needs no network.

- `maplibre-gl.mjs`, `maplibre-gl-shared.mjs`, `maplibre-gl-worker.mjs`, `maplibre-gl.css`: MapLibre GL JS 6.1.0 (BSD 3-Clause), the globe and the camera.
- `three.module.min.js`: three.js r160 (MIT), the plane, the arc and the pins.
- `land.json`: countries of Natural Earth 1:110m (public domain) through the `world-atlas` package (ISC), cut to the borders and coasts the page draws.

All of it is a pure function of the time `t` (0 to 1): `window.travel.setTime(t)` always gives the same picture.

In slideshow mode (`?mode=slide`, driven by `window.A.prepare/go/finish`) the app shows the page transparent over the slideshow for the travel move between two photos taken far apart: the photo shrinks into a pinned photo on the globe and into its pin, the plane flies, the next photo grows out of its pin. The colours come from the app's theme (`?theme=` or `prepare`).

`trip.html` is the trip move for photos a few kilometres to a hundred apart (`window.A.prepare/go/reset`, driven by the app like the plane page): a flat map in the palette's three colours (dark water, accent land, bright route and pins), a car or a boat on a curved route. Online it takes the coasts, boundaries and larger city names from OpenFreeMap vector tiles (cut down to just those); otherwise, or when the tiles don't arrive within about three seconds, it draws its own map from `land.json`.

`rivers.mjs` stitches the tile pieces of the biggest rivers into continuous lines and gives the longer ones a wider stroke (the tiles carry no river width).
