/* =========================================================================
 * archipelago / viz-macro / style.js
 *
 * THE VISUAL SYSTEM for the macro (island-network) map. Plain ES module.
 * No build step, no framework, no dependencies.
 *
 * This file does not build a page and does not know where anything is.
 * It owns only APPEARANCE: tokens, mark geometry, route strokes, chart
 * furniture. The geography agent supplies coordinates; the page agent
 * supplies layout and projection. Both consume this.
 *
 * -------------------------------------------------------------------------
 * CONTRACT WITH THE PAGE
 *
 *   1. Call `injectTokens(document)` once, or paste `CSS` into a <style>.
 *   2. Add `fontLinkTags()` to <head> (see FONT NOTE below re: CSP).
 *   3. Every mark function returns an SVG STRING for a <g> whose origin is
 *      the mark's anchor point at (0, 0), already sized in CSS pixels.
 *      The caller positions it:  `<g transform="translate(x,y)">` + mark.
 *      Marks do NOT scale with the map transform; place them in a screen-
 *      space overlay layer, or counter-scale them, or they will go to mush.
 *   4. `toElement(str)` converts any returned string to a live SVG node.
 *
 * -------------------------------------------------------------------------
 * THE THREE DESIGN DECISIONS, stated up front because the code below is
 * their consequence and a later editor needs the reasoning, not the shapes.
 *
 * (A) BOATS READ AS BOATS, AND HEADING IS CARRIED THREE TIMES OVER.
 *     A chevron is an arrow, not a boat. Every vessel here is a HULL in
 *     plan view -- pointed or raked bow, parallel sides, square stern --
 *     because that silhouette is what a boat looks like from above and the
 *     eye already knows it. Heading is then stated redundantly:
 *       1. hull asymmetry (bow vs stern),
 *       2. a bow wedge in the halo tint,
 *       3. a COURSE LINE projecting forward from the bow.
 *     The course line is the one that survives to 10 px, and it is a real
 *     chart convention rather than a decoration. The state ferry hull is
 *     double-ended because WSF Super/Olympic boats genuinely are, which
 *     would destroy heading legibility on its own -- cue (3) is why it can
 *     afford to be accurate.
 *
 * (B) THE WAREHOUSE IS THE ONLY DOUBLE-RINGED, HIGHEST-CONTRAST MARK.
 *     FID-01 is the terminus of the whole network, so it gets the loudest
 *     mark on the chart and nothing else is allowed near it: a rectilinear
 *     core (a building, not a landing), a heavy outer ring (chart idiom for
 *     "major place"), four diagonal convergence ticks (lines end HERE), and
 *     the elevator riser growing out of its top edge. Hierarchy is carried
 *     by CONTRAST and SIZE, not hue, so it survives every colour vision
 *     deficiency and greyscale printing.
 *
 * (C) THE ELEVATOR IS DRAWN AS TWO FRAMES WITH A DECLARED BREAK, NOT ONE
 *     FRAME THAT LIES. GEO is 35,786 km; the map is ~50 km wide. At the
 *     map's own scale the terminus is roughly 700 map-widths off the top
 *     of the screen, and the two non-local legs are not on this hemisphere
 *     at all. So:
 *       - a RISER rises from the warehouse a fixed number of SCREEN pixels
 *         (never a projected distance), carrying the standard drafting
 *         BREAK SYMBOL -- the double slash that means "length removed" --
 *         and the literal altitude printed beside it;
 *       - an INSET elevation shows the real three-leg geometry (+48.5 deg,
 *         0 deg, -48.5 deg converging on one GEO node) at its OWN declared
 *         scale, labelled with that scale, joined to Anacortes by a leader.
 *     Two frames each honest about its own scale beats one frame that
 *     silently compresses 35,786 km into 40 px. Everything off-scale is
 *     additionally drawn with a dedicated dash pattern so you can see that
 *     it is off-scale without reading a word.
 *
 * -------------------------------------------------------------------------
 * COLOUR POLICY (and its limits -- see UNVERIFIED at the bottom)
 *
 *   * CHROMA BUDGET. The basemap spends almost no chroma: water is a pale
 *     desaturated blue, land a pale buff, exactly as a paper chart does.
 *     All saturated colour is reserved for data marks. This is what lets
 *     a blue vessel exist on blue water.
 *   * BLUE AGAINST ORANGE is the only hue pair carrying load. Scheduled
 *     marine traffic is blue-family; chartered and bulk is orange-family.
 *   * SIX VESSEL MODES IS TOO MANY FOR HUE. Hue carries the three-way
 *     FAMILY split only. The MODE itself is carried by hull geometry,
 *     which is why the hulls are deliberately over-differentiated.
 *   * SITES CARRY ROLE IN SHAPE ALONE and are drawn in ink. Only the
 *     terminus takes an accent, because only the terminus needs to win.
 *   * NOTHING IS COLOUR-ONLY. Every mark differs in silhouette from every
 *     other mark, and every route style differs in dash pattern as well as
 *     in hue and width.
 *
 * -------------------------------------------------------------------------
 * FONT NOTE / CSP. The page's CSP allows `fonts.googleapis.com` for
 * stylesheets. The stylesheet Google serves then pulls the actual WOFF2
 * files from `fonts.gstatic.com`, which is a font-src, not a style-src.
 * If the page's CSP has a `font-src` or a restrictive `default-src`,
 * `https://fonts.gstatic.com` must be allowed there or the link will load
 * and the glyphs will not. Every stack below ends in a local fallback so
 * the map stays legible if that happens. FLAGGED, NOT VERIFIED -- I cannot
 * see the page's CSP header from here.
 * ========================================================================= */


/* ===================================================================== */
/* 1. TOKENS                                                             */
/* ===================================================================== */

/**
 * Every colour, in both themes. Keys are the CSS custom property names
 * minus the `--arch-` prefix. JS consumers read TOKENS.light.waterDeep;
 * CSS consumers read var(--arch-water-deep).
 */
export const TOKENS = {
  light: {
    /* --- basemap: low chroma on purpose --- */
    /* Luminance separation between land and water is only ~1.3:1 here, and
       that is deliberate: it is what a paper chart does, and it is what
       leaves the chroma budget free for the marks. The separation is
       carried by HUE and by the coastline stroke, not by lightness, so a
       greyscale print depends on the coastline being drawn. Nudged apart
       from #bed7e4 / #f1e8d7 after measuring it. See UNVERIFIED. */
    'water':              '#b2cfdf',
    'water-deep':         '#9dc2d6',
    'water-shoal':        '#cbe0ec',
    'land':               '#f5eee0',
    'land-unmodelled':    '#ebe5db',
    'coast':              '#5d7482',
    'coast-unmodelled':   '#9bacb6',
    'graticule':          '#9fb8c6',

    /* --- surfaces and ink --- */
    'surface':            '#ffffff',
    'surface-sunk':       '#f4f7f9',
    'border':             '#d3dde4',
    'halo':               '#ffffff',
    'ink-strong':         '#101c24',
    'ink':                '#243744',
    'ink-muted':          '#5d7483',
    'ink-faint':          '#8ea3b0',

    /* --- vessel modes: blue family / orange family / neutral + violet --- */
    'mode-state-ferry':       '#133a8a',
    'mode-county-ferry':      '#0d7489',
    /* darkened from #c2560a (2.78:1 on water, thin) to ~3.4:1 */
    'mode-charter-boat':      '#ad4a05',
    'mode-barge':             '#434f59',
    /* darkened from #7a8792 after the in-page validator measured 2.46:1
       against water -- too thin. Now ~3.6:1, and the hull is hollow. */
    'mode-truck':             '#5c6a76',
    'mode-elevator-climber':  '#7a3cb8',

    /* bow-wedge tint per family; always lighter than its hull */
    'mode-bow-cool':      '#cfe6f2',
    'mode-bow-warm':      '#ffe6c9',
    'mode-bow-neutral':   '#e7edf1',

    /* --- sites: ink-driven, one accent --- */
    'site':               '#243744',
    'site-muted':         '#6a8091',
    'site-fill':          '#ffffff',
    'terminus':           '#101c24',
    'terminus-ring':      '#c2560a',
    'terminus-fill':      '#ffffff',

    /* --- terminals: infrastructure ink, never a mode hue --- */
    'terminal':           '#3f5665',

    /* --- elevator and the scale break --- */
    'elevator':           '#7a3cb8',
    'elevator-soft':      '#e4d5f5',
    'break':              '#8a4a00',
    'break-fill':         '#fff4e6',

    /* --- states --- */
    'select':             '#0b64d6',
    'select-halo':        '#bfdcff',
    'alert':              '#b3261e',

    /* --- weather cells: one hue per type, kept off the four mode hues
       (blue / teal / orange / violet). Rain is radar green, wind amber,
       thunderstorm magenta, fog neutral grey. Drawn as a translucent fill
       with a dashed edge, so the chart underneath stays readable. --- */
    'wx-fog':             '#5f707c',
    'wx-wind':            '#8a6d00',
    'wx-rain':            '#1d7f47',
    'wx-thunderstorm':    '#b0175a',
  },

  dark: {
    'water':              '#0e1f2a',
    'water-deep':         '#091820',
    'water-shoal':        '#16303d',
    'land':               '#2b3a44',
    'land-unmodelled':    '#222e36',
    'coast':              '#86a0ae',
    'coast-unmodelled':   '#4e6472',
    'graticule':          '#2f4753',

    'surface':            '#16232c',
    'surface-sunk':       '#101b22',
    'border':             '#2c3d48',
    'halo':               '#0b161d',
    'ink-strong':         '#f2f7fa',
    'ink':                '#dde8ee',
    'ink-muted':          '#93a8b5',
    'ink-faint':          '#647c8a',

    'mode-state-ferry':       '#74a5ff',
    'mode-county-ferry':      '#3fc9de',
    'mode-charter-boat':      '#ff9b50',
    'mode-barge':             '#b6c3ce',
    'mode-truck':             '#9cacb8',
    'mode-elevator-climber':  '#c38ef7',

    'mode-bow-cool':      '#0b2742',
    'mode-bow-warm':      '#3d2007',
    'mode-bow-neutral':   '#1b262e',

    'site':               '#dde8ee',
    'site-muted':         '#7d95a3',
    'site-fill':          '#101b22',
    'terminus':           '#f2f7fa',
    'terminus-ring':      '#ff9b50',
    'terminus-fill':      '#101b22',

    'terminal':           '#a8bcc8',

    'elevator':           '#c38ef7',
    'elevator-soft':      '#2e1f45',
    'break':              '#ffb066',
    'break-fill':         '#2b1c0a',

    'select':             '#64b0ff',
    'select-halo':        '#14365c',
    'alert':              '#ff6b60',

    'wx-fog':             '#c3ced6',
    'wx-wind':            '#e9cf55',
    'wx-rain':            '#5fd08a',
    'wx-thunderstorm':    '#ff5f9e',
  },
};

/**
 * Typography. Google Fonts only.
 *
 * IBM Plex Sans: humanist, engineered for small sizes and for technical
 * documents, and it has genuinely distinct 1/l/I and 0/O -- which matters
 * when a label reads "LOP-01" next to "L0P-O1". IBM Plex Mono carries every
 * number (coordinates, distances, the scale-break altitude) so that digits
 * align in a column and cannot be mistaken for prose.
 *
 * Island names follow the paper-chart convention: land features roman and
 * letterspaced, water bodies italic and letterspaced. That is a free
 * redundant channel -- you can tell a strait from an island without colour.
 */
export const TYPE = {
  sansStack: "'IBM Plex Sans', 'Segoe UI', system-ui, -apple-system, sans-serif",
  monoStack: "'IBM Plex Mono', ui-monospace, 'Cascadia Mono', Consolas, monospace",
  googleHref:
    'https://fonts.googleapis.com/css2' +
    '?family=IBM+Plex+Mono:wght@400;500' +
    '&family=IBM+Plex+Sans:ital,wght@0,400;0,500;0,600;1,400' +
    '&display=swap',
  scale: {
    /* px, and these are map labels -- they are small on purpose */
    islandMajor: 13,
    islandMinor: 11,
    water:       11,
    site:        11,
    vesselTag:   10,
    furniture:   10,
    micro:        9,
  },
};

/** <link> tags for <head>. Preconnect included; see the CSP note above. */
export function fontLinkTags() {
  return [
    '<link rel="preconnect" href="https://fonts.googleapis.com">',
    '<link rel="preconnect" href="https://fonts.gstatic.com" crossorigin>',
    `<link rel="stylesheet" href="${TYPE.googleHref}">`,
  ].join('\n');
}

function blockFor(theme) {
  return Object.entries(TOKENS[theme])
    .map(([k, v]) => `  --arch-${k}: ${v};`)
    .join('\n');
}

/**
 * The full token stylesheet. Bare :root is light. Dark arrives twice: once
 * by system preference (escape-hatched so an explicit light theme wins) and
 * once by explicit opt-in.
 */
export const CSS = `
:root {
${blockFor('light')}

  --arch-font-sans: ${TYPE.sansStack};
  --arch-font-mono: ${TYPE.monoStack};

  /* stroke weights, so the whole map thickens or thins together */
  --arch-w-hairline: 0.75px;
  --arch-w-thin:     1px;
  --arch-w-base:     1.5px;
  --arch-w-thick:    2.25px;
  --arch-w-heavy:    3px;

  /* the off-scale dash. Anything wearing this is NOT to scale. */
  --arch-dash-offscale: 5 3 1.5 3;
  --arch-radius: 4px;
}

@media (prefers-color-scheme: dark) {
  :root:not([data-theme="light"]) {
${blockFor('dark')}
  }
}

:root[data-theme="dark"] {
${blockFor('dark')}
}

/* Map chrome. Kept minimal -- the page agent owns layout, not this file. */
.arch-map        { background: var(--arch-water); font-family: var(--arch-font-sans); }
.arch-num        { font-family: var(--arch-font-mono); font-variant-numeric: tabular-nums; }
.arch-label-land {
  font: 500 ${TYPE.scale.islandMajor}px var(--arch-font-sans);
  letter-spacing: 0.06em; fill: var(--arch-ink);
  paint-order: stroke fill; stroke: var(--arch-halo); stroke-width: 3px;
  stroke-linejoin: round;
}
.arch-label-land--minor { font-size: ${TYPE.scale.islandMinor}px; fill: var(--arch-ink-muted); }
.arch-label-water {
  font: italic 400 ${TYPE.scale.water}px var(--arch-font-sans);
  letter-spacing: 0.14em; fill: var(--arch-ink-faint);
  paint-order: stroke fill; stroke: var(--arch-water); stroke-width: 3px;
}
.arch-label-site {
  font: 500 ${TYPE.scale.site}px var(--arch-font-sans);
  fill: var(--arch-ink);
  paint-order: stroke fill; stroke: var(--arch-halo); stroke-width: 3px;
  stroke-linejoin: round;
}
.arch-label-furniture {
  font: 400 ${TYPE.scale.furniture}px var(--arch-font-mono);
  fill: var(--arch-ink-muted); font-variant-numeric: tabular-nums;
}

@media (prefers-reduced-motion: reduce) {
  .arch-map * { animation: none !important; transition: none !important; }
}
`;

/** Inject CSS once into a document. Idempotent. */
export function injectTokens(doc = document, id = 'arch-style-tokens') {
  if (doc.getElementById(id)) return doc.getElementById(id);
  const el = doc.createElement('style');
  el.id = id;
  el.textContent = CSS;
  doc.head.appendChild(el);
  return el;
}

/** Resolve a token for a theme in JS (for canvas, or for inline attrs). */
export function token(name, theme = 'light') {
  return TOKENS[theme][name.replace(/^--arch-/, '')];
}

/** Turn any mark string into a live SVG element. */
export function toElement(svgString) {
  const wrap = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  wrap.innerHTML = svgString;
  return wrap.firstElementChild;
}


/* ===================================================================== */
/* 2. VOCABULARY -- mirrors the database CHECK constraints exactly        */
/* ===================================================================== */

/** net.vessel.mode */
export const VESSEL_MODES = [
  'state_ferry', 'county_ferry', 'charter_boat',
  'barge', 'truck', 'elevator_climber',
];

/** loc.site.role */
export const SITE_ROLES = [
  'collection', 'consolidation', 'manufacture',
  'consolidation_and_distribution', 'origin',
];

/** plan.terminal.kind */
export const TERMINAL_KINDS = ['state_ferry', 'county_ferry', 'port', 'charter_dock'];

/** Human labels. The legend uses these; nothing should invent its own. */
export const LABELS = {
  state_ferry:      'State ferry',
  county_ferry:     'County ferry',
  charter_boat:     'Charter boat',
  barge:            'Barge',
  truck:            'Truck (drayage)',
  elevator_climber: 'Elevator climber',
  collection:       'Collection yard',
  consolidation:    'Consolidation',
  manufacture:      'Manufacture',
  consolidation_and_distribution: 'Consolidation + distribution',
  origin:           'Origin landing',
  port:             'Port',
  charter_dock:     'Charter dock',
};


/* ===================================================================== */
/* 3. VESSEL MARKS                                                       */
/* ===================================================================== */

/*
 * Local frame: hull is centred on (0,0) and points toward -y (north) at
 * heading 0. Heading is degrees clockwise from true north, matching the
 * project's bearing convention and AIS.
 *
 * Every hull below is a different SILHOUETTE, not a different colour of
 * the same silhouette. Deuteranopes, tritanopes, greyscale printers and
 * anyone looking at a 12 px mark out of the corner of their eye all get
 * the mode from the outline.
 */
const HULLS = {
  /* Double-ended, long, broad. WSF Super/Olympic boats really are double-
     ended, so this is accurate as well as distinctive -- and it is the
     reason the course line exists, because the hull alone cannot say which
     end is forward. */
  state_ferry: {
    path: 'M0,-9.5 L4.4,-4 L4.4,4 L0,9.5 L-4.4,4 L-4.4,-4 Z',
    /* The bow wedge fills the ENTIRE forward taper rather than tipping it.
       At 14 px a 4 px tint chip is invisible; a whole light end is not. */
    bow:  'M0,-9.5 L3.9,-3.6 L-3.9,-3.6 Z',
    bowTint: 'cool', length: 19, cue: true,
  },
  /* The same idea, visibly smaller and stubbier: MV Guemes crosses 0.7 mi.
     HOLLOW, and that is the important part. The in-page validator measured
     state_ferry against county_ferry at ΔE 6.2 under deuteranopia -- their
     hue separation is simply gone for ~6% of men, and "a smaller one of the
     same shape" is too weak a cue to carry a mode on its own. Filled versus
     outlined is a categorical difference that survives dichromacy,
     greyscale and 12 px. Accuracy loses to legibility here, as the brief
     says it should. */
  county_ferry: {
    path: 'M0,-6.6 L3.3,-2.8 L3.3,2.8 L0,6.6 L-3.3,2.8 L-3.3,-2.8 Z',
    bow:  'M0,-6.6 L3.0,-2.5 L-3.0,-2.5 Z',
    bowTint: 'cool', length: 13.2, cue: true, hollow: true,
  },
  /* Single-ended, sharp bow, square transom. Small. Unmistakably a boat. */
  charter_boat: {
    path: 'M0,-6.2 L2.9,-1.6 L2.9,5.4 L-2.9,5.4 L-2.9,-1.6 Z',
    bow:  'M0,-6.2 L2.7,-1.4 L-2.7,-1.4 Z',
    bowTint: 'warm', length: 11.6, cue: true,
  },
  /* A true box: square ends, wide beam, no rake. Barges are the fat ones.
     Aspect ratio is the differentiator against the truck (9.2 x 15 vs
     5.8 x 14) because at 14 px a raked bow is not a readable feature. */
  barge: {
    path: 'M-4.6,-7.5 L4.6,-7.5 L4.6,7.5 L-4.6,7.5 Z',
    bow:  'M-4.6,-7.5 L4.6,-7.5 L4.6,-4.6 L-4.6,-4.6 Z',
    bowTint: 'warm', length: 15, cue: true,
  },
  /* Narrow, long, rounded corners, cab band at the front. Also HOLLOW:
     it was the closest pair to the barge under every simulation, and the
     white fill additionally lifts it off the water, which is what fixed
     its 2.46:1 contrast. The only mark that lives on land, which is itself
     most of the disambiguation. */
  truck: {
    path: 'M-2.9,-7 L2.9,-7 Q3.4,-7 3.4,-6.3 L3.4,6.3 Q3.4,7 2.9,7 L-2.9,7 Q-3.4,7 -3.4,6.3 L-3.4,-6.3 Q-3.4,-7 -2.9,-7 Z',
    bow:  'M-2.9,-7 L2.9,-7 Q3.4,-7 3.4,-6.3 L3.4,-3.4 L-3.4,-3.4 L-3.4,-6.3 Q-3.4,-7 -2.9,-7 Z',
    bowTint: 'neutral', length: 14, cue: true, hollow: true,
  },
  /* A capsule with a light end. Only ever drawn on the riser, where its
     heading is always "up" and no other mark can appear beside it, so it
     gets no heading cue at all. */
  elevator_climber: {
    path: 'M-3.4,-5.6 Q-3.4,-6.4 -2.6,-6.4 L2.6,-6.4 Q3.4,-6.4 3.4,-5.6 L3.4,5.6 Q3.4,6.4 2.6,6.4 L-2.6,6.4 Q-3.4,6.4 -3.4,5.6 Z',
    bow:  'M-3.4,-5.6 Q-3.4,-6.4 -2.6,-6.4 L2.6,-6.4 Q3.4,-6.4 3.4,-5.6 L3.4,-4.2 L-3.4,-4.2 Z',
    bowTint: 'neutral', length: 12.8, cue: false,
  },
};

const BOW_TINT_VAR = {
  cool: 'var(--arch-mode-bow-cool)',
  warm: 'var(--arch-mode-bow-warm)',
  neutral: 'var(--arch-mode-bow-neutral)',
};

/** Colour for a mode, as a CSS var reference. */
export function modeColor(mode) {
  return `var(--arch-mode-${String(mode).replace(/_/g, '-')})`;
}

/**
 * A vessel.
 *
 * @param {string}  mode     one of VESSEL_MODES
 * @param {number}  heading  degrees clockwise from true north
 * @param {boolean} selected
 * @param {object}  [opts]
 *   @param {number}  [opts.size=1]     uniform scale; 1 == ~14-19 px long
 *   @param {string}  [opts.label]      VesselWatch-style tag, e.g. "MV Samish"
 *   @param {boolean} [opts.course=true] draw the forward course line
 *   @param {string}  [opts.id]
 * @returns {string} an SVG <g>, anchored at the vessel's position
 */
export function vesselMark(mode, heading = 0, selected = false, opts = {}) {
  const spec = HULLS[mode];
  if (!spec) throw new Error(`vesselMark: unknown mode "${mode}"`);
  const { size = 1, label, course = true, id } = opts;
  const c = modeColor(mode);
  const parts = [];

  /* Selection ring sits UNDER the hull so it never eats the silhouette.
     It is a ring plus a thicker halo: shape change, not just colour. */
  if (selected) {
    const r = spec.length * 0.62;
    parts.push(
      `<circle r="${r.toFixed(1)}" fill="var(--arch-select-halo)" stroke="var(--arch-select)" stroke-width="1.5" opacity="0.95"/>`
    );
  }

  /* HEADING CUE: a detached chevron ahead of the bow.
     This replaced a forward "course line" after looking at the rendered
     preview: a hull with a long thin stick on it reads as a thumbtack, not
     as a boat under way. A chevron sitting off the bow is unambiguous about
     direction, keeps the hull silhouette clean, and is VesselWatch's own
     idiom demoted from "the whole mark" to "the heading indicator".
     On selection it gains a course line behind it -- the chart convention
     for a predicted track -- because then there is room for detail. */
  if (course && spec.cue) {
    const bowY = -spec.length / 2;
    const gap = 2.4;
    /* A BROAD V (apex ~95 deg) reads as an arrowhead; a narrow one reads as
       a bracket once it is rotated off the axis and antialiased. */
    const ch = Math.max(3.2, spec.length * 0.22);
    const cw = Math.max(3.4, spec.length * 0.24);
    const baseY = bowY - gap;
    const apexY = baseY - ch;
    const chev = `M${-cw.toFixed(2)},${baseY.toFixed(1)} L0,${apexY.toFixed(1)} L${cw.toFixed(2)},${baseY.toFixed(1)}`;

    if (selected) {
      const trackY = apexY - spec.length * 0.7;
      parts.push(
        `<path d="M0,${baseY.toFixed(1)} L0,${trackY.toFixed(1)}" stroke="var(--arch-halo)" stroke-width="3.5" stroke-linecap="round"/>`,
        `<path d="M0,${baseY.toFixed(1)} L0,${trackY.toFixed(1)}" stroke="${c}" stroke-width="1.3" stroke-linecap="round" stroke-dasharray="3 2.5"/>`
      );
    }
    parts.push(
      `<path d="${chev}" fill="none" stroke="var(--arch-halo)" stroke-width="${selected ? 4.2 : 3.4}" stroke-linecap="round" stroke-linejoin="round"/>`,
      `<path d="${chev}" fill="none" stroke="${selected ? 'var(--arch-select)' : c}" ` +
      `stroke-width="${selected ? 2.2 : 1.8}" stroke-linecap="round" stroke-linejoin="round"/>`
    );
  }

  /* Halo -> hull -> bow wedge -> hull outline. The halo is what lets the
     same mark sit on pale water and on dark land without restyling.
     FILL vs OUTLINE is a load-bearing channel, not a decoration: on a
     hollow hull the body is the surface colour and the BOW is the solid
     one, which inverts the figure/ground of a filled hull and so reads
     differently even when hue is unavailable. */
  parts.push(
    `<path d="${spec.path}" fill="none" stroke="var(--arch-halo)" stroke-width="${selected ? 4.5 : 3.4}" stroke-linejoin="round"/>`
  );
  if (spec.hollow) {
    parts.push(
      `<path d="${spec.path}" fill="var(--arch-site-fill)" stroke="none"/>`,
      `<path d="${spec.bow}" fill="${c}" stroke="none"/>`,
      `<path d="${spec.path}" fill="none" stroke="${selected ? 'var(--arch-select)' : c}" ` +
      `stroke-width="${selected ? 2.1 : 1.7}" stroke-linejoin="round"/>`
    );
  } else {
    parts.push(
      `<path d="${spec.path}" fill="${c}" stroke="none"/>`,
      `<path d="${spec.bow}" fill="${BOW_TINT_VAR[spec.bowTint]}" stroke="none"/>`,
      `<path d="${spec.path}" fill="none" stroke="${selected ? 'var(--arch-select)' : c}" ` +
      `stroke-width="${selected ? 1.6 : 0.75}" stroke-linejoin="round"/>`
    );
  }

  /* VesselWatch-style tag. It is deliberately OUTSIDE the rotation group,
     so it stays horizontal and to the right of the hull at every heading --
     a tag that rotates with the boat is unreadable at half the compass. */
  let tag = '';
  if (label) {
    /* Cleared past the chevron's reach (length/2 + gap + chevron height),
       which it was colliding with at easterly headings. */
    const dx = spec.length / 2 + Math.max(3.2, spec.length * 0.22) + 9;
    const w = label.length * 5.6 + 8;
    tag =
      `<g transform="translate(${dx.toFixed(1)},0)">` +
      `<rect x="0" y="-7" rx="2.5" width="${w.toFixed(1)}" height="14" ` +
      `fill="var(--arch-surface)" stroke="var(--arch-border)" stroke-width="0.75" opacity="0.94"/>` +
      `<rect x="0" y="-7" rx="2.5" width="3" height="14" fill="${c}"/>` +
      `<text x="6" y="3.5" font-family="var(--arch-font-sans)" font-size="${TYPE.scale.vesselTag}" ` +
      `font-weight="500" fill="var(--arch-ink)">${escapeXml(label)}</text></g>`;
  }

  return (
    `<g class="arch-vessel arch-vessel--${mode}"${id ? ` id="${id}"` : ''} ` +
    `data-mode="${mode}" data-heading="${heading}"${selected ? ' data-selected="true"' : ''} ` +
    `transform="scale(${size})">` +
    `<g transform="rotate(${Number(heading).toFixed(1)})">${parts.join('')}</g>${tag}</g>`
  );
}


/* ===================================================================== */
/* 4. SITE MARKS                                                         */
/* ===================================================================== */

/*
 * Role is carried entirely by SILHOUETTE. Sites are drawn in ink; only the
 * terminus takes an accent, because hierarchy should be spent once.
 *
 *   origin         small hollow circle, thin, muted  -- an unmodelled landing
 *   collection     hollow circle, full weight        -- gathers material
 *   manufacture    diamond                           -- a process node
 *   consolidation  hexagon                           -- a gathering point
 *   consolidation_and_distribution                   -- THE TERMINUS (see B)
 */
function regularPolygon(n, r, rotateDeg = 0) {
  const pts = [];
  for (let i = 0; i < n; i++) {
    const a = (i / n) * Math.PI * 2 + (rotateDeg * Math.PI) / 180 - Math.PI / 2;
    pts.push(`${(Math.cos(a) * r).toFixed(2)},${(Math.sin(a) * r).toFixed(2)}`);
  }
  return `M${pts.join(' L')} Z`;
}

/**
 * A site.
 * @param {string} role one of SITE_ROLES
 * @param {object} [opts] {size=1, selected=false, label, id}
 * @returns {string} an SVG <g> anchored at the site position
 */
export function siteMark(role, opts = {}) {
  const { size = 1, selected = false, label, id } = opts;
  if (!SITE_ROLES.includes(role)) throw new Error(`siteMark: unknown role "${role}"`);
  const body = [];

  if (role === 'consolidation_and_distribution') {
    /* ---- THE TERMINUS. Decision (B). ------------------------------- */
    /* Four diagonal convergence ticks: the network ENDS here.          */
    /* EIGHT ticks, offset 22.5 deg. Four at the diagonals read as a pair of
       ears on an alarm clock; eight read as a hub, and the offset leaves
       the top of the mark clear for the elevator riser to grow out of. */
    const ticks = [22.5, 67.5, 112.5, 157.5, 202.5, 247.5, 292.5, 337.5].map((deg) => {
      const a = (deg * Math.PI) / 180;
      const x0 = Math.cos(a) * 12.4, y0 = Math.sin(a) * 12.4;
      const x1 = Math.cos(a) * 15.6, y1 = Math.sin(a) * 15.6;
      return `<path d="M${x1.toFixed(1)},${y1.toFixed(1)} L${x0.toFixed(1)},${y0.toFixed(1)}" ` +
             `stroke="var(--arch-terminus-ring)" stroke-width="2" stroke-linecap="round"/>`;
    }).join('');
    body.push(
      `<circle r="11.5" fill="var(--arch-halo)" opacity="0.85"/>`,
      ticks,
      /* heavy outer ring = chart idiom for a major place */
      `<circle r="11.5" fill="var(--arch-terminus-fill)" stroke="var(--arch-terminus-ring)" stroke-width="2.5"/>`,
      /* inner ring: the double circle */
      `<circle r="8" fill="none" stroke="var(--arch-terminus)" stroke-width="1" opacity="0.5"/>`,
      /* rectilinear core: a BUILDING, not a landing. Gabled roofline so it
         is not just "a square" at a glance. */
      `<path d="M-5.4,1.6 L-5.4,5.4 L5.4,5.4 L5.4,1.6 L0,-4.6 Z" ` +
      `fill="var(--arch-terminus)" stroke="none"/>`,
      `<rect x="-1.5" y="2.2" width="3" height="3.2" fill="var(--arch-terminus-fill)"/>`
    );
  } else if (role === 'consolidation') {
    body.push(
      `<path d="${regularPolygon(6, 9)}" fill="var(--arch-halo)" stroke="var(--arch-halo)" stroke-width="3" stroke-linejoin="round"/>`,
      `<path d="${regularPolygon(6, 9)}" fill="var(--arch-site-fill)" stroke="var(--arch-site)" stroke-width="2" stroke-linejoin="round"/>`,
      `<path d="${regularPolygon(6, 4)}" fill="var(--arch-site)"/>`
    );
  } else if (role === 'manufacture') {
    body.push(
      `<path d="${regularPolygon(4, 8.5)}" fill="var(--arch-halo)" stroke="var(--arch-halo)" stroke-width="3" stroke-linejoin="round"/>`,
      `<path d="${regularPolygon(4, 8.5)}" fill="var(--arch-site-fill)" stroke="var(--arch-site)" stroke-width="2" stroke-linejoin="round"/>`,
      /* a short bar across: "something happens to material here" */
      `<path d="M-3.4,0 L3.4,0" stroke="var(--arch-site)" stroke-width="2" stroke-linecap="round"/>`
    );
  } else if (role === 'collection') {
    body.push(
      `<circle r="7" fill="var(--arch-halo)" stroke="var(--arch-halo)" stroke-width="3"/>`,
      `<circle r="7" fill="var(--arch-site-fill)" stroke="var(--arch-site)" stroke-width="2"/>`,
      `<circle r="2.6" fill="var(--arch-site)"/>`
    );
  } else {
    /* origin: deliberately quiet. These are unmodelled landings and there
       are eight of them; if they shout, the map is unreadable. */
    body.push(
      `<circle r="4.2" fill="var(--arch-halo)" stroke="var(--arch-halo)" stroke-width="2.5"/>`,
      `<circle r="4.2" fill="var(--arch-site-fill)" stroke="var(--arch-site-muted)" stroke-width="1.25"/>`
    );
  }

  if (selected) {
    body.unshift(
      `<circle r="${role === 'consolidation_and_distribution' ? 19 : 12}" ` +
      `fill="var(--arch-select-halo)" stroke="var(--arch-select)" stroke-width="1.5"/>`
    );
  }

  let text = '';
  if (label) {
    const dy = role === 'consolidation_and_distribution' ? 28 : 18;
    text = `<text class="arch-label-site" x="0" y="${dy}" text-anchor="middle">${escapeXml(label)}</text>`;
  }

  return (
    `<g class="arch-site arch-site--${role}"${id ? ` id="${id}"` : ''} data-role="${role}" ` +
    `transform="scale(${size})">${body.join('')}${text}</g>`
  );
}


/* ===================================================================== */
/* 5. TERMINAL MARKS                                                     */
/* ===================================================================== */

/*
 * A terminal is not a site -- it holds no inventory and has no slot master.
 * It is where a hull touches land. The glyph is the paper-chart pier: a
 * stem out from shore with a head on it. Kind is carried by the head, and
 * all four are drawn in one infrastructure ink so terminals never compete
 * with vessels for the eye.
 *
 * Local frame: the SHORE END is at (0,0) and the pier runs toward -y, so
 * the caller rotates by the bearing from shore to open water.
 */
export function terminalMark(kind, opts = {}) {
  const { size = 1, selected = false, label, id } = opts;
  if (!TERMINAL_KINDS.includes(kind)) throw new Error(`terminalMark: unknown kind "${kind}"`);
  const ink = 'var(--arch-terminal)';
  const head = [];

  if (kind === 'state_ferry') {
    /* double head: the big multi-stop terminal */
    head.push(
      `<path d="M-6,-9 L6,-9" stroke="${ink}" stroke-width="2.25" stroke-linecap="round"/>`,
      `<path d="M-4.2,-12 L4.2,-12" stroke="${ink}" stroke-width="2.25" stroke-linecap="round"/>`
    );
  } else if (kind === 'county_ferry') {
    head.push(`<path d="M-5,-9.5 L5,-9.5" stroke="${ink}" stroke-width="2.25" stroke-linecap="round"/>`);
  } else if (kind === 'port') {
    /* a wharf block rather than a bar: a quay, not a slip */
    head.push(`<rect x="-5.5" y="-12.5" width="11" height="4.5" rx="1" fill="${ink}"/>`);
  } else {
    /* charter_dock: dashed, because no charter operator is under contract.
       The style says "hypothetical" without a word of text. */
    head.push(
      `<path d="M-4,-9 L4,-9" stroke="${ink}" stroke-width="2" stroke-linecap="round" ` +
      `stroke-dasharray="2.5 2"/>`
    );
  }

  const body = [
    `<path d="M0,0 L0,-9.5" stroke="var(--arch-halo)" stroke-width="4" stroke-linecap="round"/>`,
    `<path d="M0,0 L0,-9.5" stroke="${ink}" stroke-width="1.75" stroke-linecap="round"` +
      (kind === 'charter_dock' ? ' stroke-dasharray="3 2"' : '') + `/>`,
    ...head,
  ];
  if (selected) {
    body.unshift(`<circle cy="-7" r="13" fill="var(--arch-select-halo)" stroke="var(--arch-select)" stroke-width="1.5"/>`);
  }

  /* y=18 clears the selection ring (centred at -7, r 13, so it reaches +6)
     plus the label's own 3 px halo stroke. */
  const text = label
    ? `<text class="arch-label-site" x="0" y="18" text-anchor="middle">${escapeXml(label)}</text>`
    : '';

  return (
    `<g class="arch-terminal arch-terminal--${kind}"${id ? ` id="${id}"` : ''} ` +
    `data-kind="${kind}" transform="scale(${size})">${body.join('')}${text}</g>`
  );
}


/* ===================================================================== */
/* 6. ROUTES AND ISLANDS                                                 */
/* ===================================================================== */

/*
 * Route style. Dash pattern is the primary channel; width is the second;
 * hue is the third. Printed in greyscale, with every colour collapsed, the
 * six route types are still six route types.
 */
const ROUTE = {
  state_ferry:  { width: 3,    dash: 'none',        opacity: 0.9,  cap: 'round' },
  county_ferry: { width: 2.25, dash: 'none',        opacity: 0.9,  cap: 'round' },
  charter_boat: { width: 1.5,  dash: '6 4',         opacity: 0.85, cap: 'butt'  },
  barge:        { width: 2.5,  dash: '12 5',        opacity: 0.8,  cap: 'butt'  },
  truck:        { width: 1.75, dash: '1 3.5',       opacity: 0.9,  cap: 'round' },
  /* the only style that means "not to scale" */
  elevator_climber: { width: 2.5, dash: '5 3 1.5 3', opacity: 1, cap: 'butt' },
};

/**
 * @param {string} mode one of VESSEL_MODES
 * @param {object} [opts] {selected=false, casing=true}
 * @returns {{stroke,strokeWidth,strokeDasharray,strokeLinecap,opacity,fill,
 *            attrs:string, casing:{...}|null}}
 *   `attrs` is a ready-to-paste SVG attribute string for a <path>.
 *   `casing` is the halo stroke to draw UNDERNEATH, so routes stay legible
 *   where they cross land or each other. Draw all casings, then all routes.
 */
export function routeStyle(mode, opts = {}) {
  const r = ROUTE[mode];
  if (!r) throw new Error(`routeStyle: unknown mode "${mode}"`);
  const { selected = false, casing = true } = opts;
  const stroke = selected ? 'var(--arch-select)' : modeColor(mode);
  const width = r.width * (selected ? 1.4 : 1);

  const main = {
    stroke,
    strokeWidth: width,
    strokeDasharray: r.dash,
    strokeLinecap: r.cap,
    opacity: selected ? 1 : r.opacity,
    fill: 'none',
  };
  const cas = casing
    ? { stroke: 'var(--arch-halo)', strokeWidth: width + 2.5, strokeDasharray: 'none',
        strokeLinecap: r.cap, opacity: 0.75, fill: 'none' }
    : null;

  return { ...main, attrs: attrString(main), casing: cas ? { ...cas, attrs: attrString(cas) } : null };
}

/**
 * Island fill and coastline.
 *
 * A modelled island (one that has a loc.site row) gets a crisp coastline and
 * full land tone. An unmodelled island gets a flatter fill and a DOTTED
 * coastline -- an edge treatment, not merely a paler colour, so "is this in
 * the model?" is answerable in greyscale and at a glance.
 *
 * @param {boolean} isModelled
 * @param {object} [opts] {selected=false}
 */
export function islandStyle(isModelled, opts = {}) {
  const { selected = false } = opts;
  const s = isModelled
    ? { fill: 'var(--arch-land)', stroke: selected ? 'var(--arch-select)' : 'var(--arch-coast)',
        strokeWidth: selected ? 2 : 1, strokeDasharray: 'none', strokeLinejoin: 'round', fillOpacity: 1 }
    : { fill: 'var(--arch-land-unmodelled)', stroke: 'var(--arch-coast-unmodelled)',
        strokeWidth: 1, strokeDasharray: '2 2', strokeLinejoin: 'round', fillOpacity: 1 };
  return { ...s, attrs: attrString(s) };
}

/** Water, for the <rect> or <path> under everything. */
export function waterStyle(depth = 'base') {
  const fill = depth === 'deep' ? 'var(--arch-water-deep)'
             : depth === 'shoal' ? 'var(--arch-water-shoal)'
             : 'var(--arch-water)';
  return { fill, stroke: 'none', attrs: `fill="${fill}" stroke="none"` };
}


/* ===================================================================== */
/* 7. CHART FURNITURE -- scale bar and north arrow                       */
/* ===================================================================== */

const NICE = [1, 2, 5, 10, 20, 25, 50, 100, 200, 250, 500];

function niceLength(maxMeters) {
  const pow = Math.pow(10, Math.floor(Math.log10(maxMeters)));
  for (let i = NICE.length - 1; i >= 0; i--) {
    const v = NICE[i] * pow / 10;
    if (v <= maxMeters) return v;
  }
  return maxMeters;
}

/**
 * A marine scale bar: alternating light/dark segments in kilometres, with a
 * second, plainer bar in NAUTICAL MILES beneath it. This is a chart of a
 * ferry network; distances in the source data are km, distances a mariner
 * quotes are nmi, and showing one without the other invites a silent unit
 * error -- the exact failure this project has already been bitten by once.
 *
 * @param {object} opts
 *   @param {number} opts.metersPerPixel  REQUIRED. From the page's projection.
 *   @param {number} [opts.maxWidth=180]  budget in px
 *   @param {boolean} [opts.nautical=true]
 * @returns {string} an SVG <g> anchored at its TOP-LEFT
 */
export function scaleBar(opts = {}) {
  const { metersPerPixel, maxWidth = 180, nautical = true } = opts;
  if (!metersPerPixel || metersPerPixel <= 0) {
    throw new Error('scaleBar: metersPerPixel is required and must be > 0');
  }
  const meters = niceLength(maxWidth * metersPerPixel);
  const px = meters / metersPerPixel;
  const segs = 4;
  const segPx = px / segs;
  const kmLabel = meters >= 1000 ? `${+(meters / 1000).toFixed(2)} km` : `${meters} m`;

  const bars = [];
  for (let i = 0; i < segs; i++) {
    bars.push(
      `<rect x="${(i * segPx).toFixed(2)}" y="0" width="${segPx.toFixed(2)}" height="6" ` +
      `fill="${i % 2 ? 'var(--arch-surface)' : 'var(--arch-ink)'}" ` +
      `stroke="var(--arch-ink)" stroke-width="0.75"/>`
    );
  }

  let nmi = '';
  if (nautical) {
    const nmiMeters = niceLengthNmi(maxWidth * metersPerPixel);
    const nmiPx = nmiMeters / metersPerPixel;
    nmi =
      `<g transform="translate(0,20)">` +
      `<path d="M0,0 L${nmiPx.toFixed(2)},0" stroke="var(--arch-ink-muted)" stroke-width="1.25"/>` +
      `<path d="M0,-3 L0,3 M${nmiPx.toFixed(2)},-3 L${nmiPx.toFixed(2)},3" ` +
      `stroke="var(--arch-ink-muted)" stroke-width="1.25"/>` +
      `<text class="arch-label-furniture" x="${(nmiPx + 6).toFixed(2)}" y="3.5">` +
      `${+(nmiMeters / 1852).toFixed(2)} nmi</text></g>`;
  }

  return (
    `<g class="arch-scalebar" data-meters="${meters}">` +
    `<rect x="-8" y="-20" width="${(px + 74).toFixed(1)}" height="${nautical ? 54 : 34}" rx="4" ` +
    `fill="var(--arch-surface)" stroke="var(--arch-border)" stroke-width="1" opacity="0.92"/>` +
    bars.join('') +
    `<text class="arch-label-furniture" x="0" y="-7">0</text>` +
    `<text class="arch-label-furniture" x="${(px + 6).toFixed(2)}" y="5.5">${kmLabel}</text>` +
    nmi + `</g>`
  );
}

function niceLengthNmi(maxMeters) {
  const maxNmi = maxMeters / 1852;
  const pow = Math.pow(10, Math.floor(Math.log10(maxNmi)));
  for (let i = NICE.length - 1; i >= 0; i--) {
    const v = (NICE[i] * pow) / 10;
    if (v <= maxNmi) return v * 1852;
  }
  return maxMeters;
}

/**
 * North arrow. A slim chart needle: north half solid, south half hollow,
 * with an N above it. Shape alone carries the meaning.
 *
 * `declinationDeg` draws a second, dashed MAGNETIC needle. It is optional
 * and has NO default, deliberately: the magnetic declination at Anacortes
 * is real, time-varying and NOT SOURCED anywhere in this project, and this
 * file will not invent one. Pass it only if someone sources it.
 *
 * @param {object} [opts] {size=1, rotation=0, declinationDeg=null, label='N'}
 * @returns {string} an SVG <g> anchored at the needle's CENTRE
 */
export function northArrow(opts = {}) {
  const { size = 1, rotation = 0, declinationDeg = null, label = 'N' } = opts;
  const mag = (declinationDeg != null)
    ? `<g transform="rotate(${declinationDeg})">` +
      `<path d="M0,-15 L0,15" stroke="var(--arch-ink-muted)" stroke-width="1" stroke-dasharray="3 2"/>` +
      `<path d="M0,-18 L2.4,-14 L-2.4,-14 Z" fill="none" stroke="var(--arch-ink-muted)" stroke-width="1"/>` +
      `<text class="arch-label-furniture" x="5" y="-14">MN</text></g>`
    : '';

  return (
    `<g class="arch-north" transform="scale(${size}) rotate(${rotation})">` +
    `<circle r="20" fill="var(--arch-surface)" stroke="var(--arch-border)" stroke-width="1" opacity="0.92"/>` +
    mag +
    /* north half: solid */
    `<path d="M0,-16 L4.2,2 L0,-1.5 Z" fill="var(--arch-ink-strong)"/>` +
    `<path d="M0,-16 L-4.2,2 L0,-1.5 Z" fill="var(--arch-ink-strong)" opacity="0.72"/>` +
    /* south half: hollow */
    `<path d="M0,14 L4.2,2 L0,-1.5 Z" fill="none" stroke="var(--arch-ink-muted)" stroke-width="0.9" stroke-linejoin="round"/>` +
    `<path d="M0,14 L-4.2,2 L0,-1.5 Z" fill="none" stroke="var(--arch-ink-muted)" stroke-width="0.9" stroke-linejoin="round"/>` +
    `<text x="0" y="-18.5" text-anchor="middle" font-family="var(--arch-font-sans)" ` +
    `font-size="10" font-weight="600" fill="var(--arch-ink)">${escapeXml(label)}</text>` +
    `</g>`
  );
}


/* ===================================================================== */
/* 8. THE ELEVATOR, AND THE SCALE BREAK                                  */
/* ===================================================================== */

/**
 * The numbers the break is honest about. Printed on the map, not hidden in
 * a tooltip -- that is the whole point of decision (C).
 *
 * The leg latitudes and the GEO altitude come from the brief. GEO altitude
 * is a physical constant of Earth rotation and is safe to state; the leg
 * siting is a design given, NOT a sourced engineering decision.
 */
export const SCALE_BREAK = {
  geoAltitudeKm: 35786,
  mapExtentKmApprox: 50,
  legLatitudes: [48.5, 0, -48.5],
  baseIsland: 'Fidalgo',
  basePlace: 'Anacortes',
  /** How many map-widths off-screen GEO would be at the map's own scale. */
  get offScreenFactor() {
    return Math.round(this.geoAltitudeKm / this.mapExtentKmApprox);
  },
};

/** One sentence the page MUST print next to anything off-scale. */
export function scaleBreakNote() {
  return (
    `Not to scale. The geostationary terminus is ${SCALE_BREAK.geoAltitudeKm.toLocaleString('en-US')} km up — ` +
    `about ${SCALE_BREAK.offScreenFactor.toLocaleString('en-US')}× the width of this chart. ` +
    `The riser is broken, not compressed.`
  );
}

/**
 * THE RISER. Decision (C), part one.
 *
 * Grows upward out of the warehouse mark for a fixed number of SCREEN
 * pixels. It is never a projected length and must never be scaled with the
 * map transform. Carries the drafting break symbol and the altitude.
 *
 * @param {object} [opts]
 *   @param {number}  [opts.height=150]  px from the warehouse to the GEO cap
 *   @param {boolean} [opts.climber=true] show a climber on the tether
 *   @param {number}  [opts.climberT=0.38] 0 at base, 1 at GEO
 *   @param {boolean} [opts.selected=false]
 * @returns {string} an SVG <g> anchored at the WAREHOUSE position
 */
export function elevatorRiser(opts = {}) {
  const { height = 150, climber = true, climberT = 0.38, selected = false } = opts;
  const topY = -height;
  const breakY = -height * 0.52;          /* where the length is removed */
  const el = 'var(--arch-elevator)';
  const parts = [];

  /* tether, in two segments with a gap at the break. The gap is the honest
     bit: the line is literally discontinuous because the distance is. */
  const seg = (y0, y1) =>
    `<path d="M0,${y0.toFixed(1)} L0,${y1.toFixed(1)}" stroke="var(--arch-halo)" stroke-width="5" stroke-linecap="butt"/>` +
    `<path d="M0,${y0.toFixed(1)} L0,${y1.toFixed(1)}" stroke="${el}" stroke-width="${selected ? 3 : 2.25}" ` +
    `stroke-dasharray="var(--arch-dash-offscale, 5 3 1.5 3)" stroke-linecap="butt"/>`;

  parts.push(seg(-14, breakY + 9), seg(breakY - 9, topY + 9));

  /* THE BREAK SYMBOL: the standard double slash across a shortened member. */
  parts.push(
    `<g transform="translate(0,${breakY.toFixed(1)})">` +
    `<rect x="-13" y="-11" width="26" height="22" fill="var(--arch-break-fill)" ` +
    `stroke="var(--arch-break)" stroke-width="1" rx="2" opacity="0.95"/>` +
    `<path d="M-8,4 L8,-4 M-8,10 L8,2" stroke="var(--arch-break)" stroke-width="2" stroke-linecap="round"/>` +
    `<path d="M-8,-8 L8,-8" stroke="var(--arch-break)" stroke-width="1" stroke-dasharray="2 2"/>` +
    `<text class="arch-label-furniture" x="17" y="-2" fill="var(--arch-break)">` +
    `${SCALE_BREAK.geoAltitudeKm.toLocaleString('en-US')} km</text>` +
    `<text class="arch-label-furniture" x="17" y="9" fill="var(--arch-break)">removed</text>` +
    `</g>`
  );

  /* base collar: the riser is ATTACHED to the warehouse, not floating. */
  parts.push(
    `<path d="M-9,-11 L9,-11 L6,-16 L-6,-16 Z" fill="var(--arch-elevator-soft)" ` +
    `stroke="${el}" stroke-width="1.25" stroke-linejoin="round"/>`
  );

  /* a climber on the tether, below the break so its position is meaningful */
  if (climber) {
    const t = Math.max(0, Math.min(0.9, climberT));
    const y = -16 - (Math.abs(breakY) - 25) * t;
    parts.push(`<g transform="translate(0,${y.toFixed(1)}) scale(0.72)">${
      vesselMark('elevator_climber', 0, false, { course: false })
    }</g>`);
  }

  /* GEO terminus: a flat station bar, the one thing at the top. */
  parts.push(
    `<g transform="translate(0,${topY.toFixed(1)})">` +
    `<rect x="-19" y="-5" width="38" height="10" rx="2" fill="var(--arch-surface)" ` +
    `stroke="${el}" stroke-width="2"/>` +
    `<rect x="-11" y="-2" width="22" height="4" fill="${el}" opacity="0.5"/>` +
    `<path d="M-25,0 L-19,0 M19,0 L25,0" stroke="${el}" stroke-width="2" stroke-linecap="round"/>` +
    `<text class="arch-label-furniture" x="0" y="-11" text-anchor="middle" fill="var(--arch-elevator)">GEO</text>` +
    `</g>`
  );

  return (
    `<g class="arch-elevator-riser" data-offscale="true" aria-label="${escapeXml(scaleBreakNote())}">` +
    parts.join('') + `</g>`
  );
}

/**
 * THE INSET. Decision (C), part two.
 *
 * A side elevation of the real three-leg geometry at its OWN declared
 * scale: the base at +48.5 deg, the mirror at -48.5 deg, the equatorial leg
 * at 0 deg, all converging on one geostationary node. The map cannot hold
 * this; a second frame can, as long as it says what scale it is at.
 *
 * Anchored at its TOP-LEFT. Draw a leader from it to Anacortes.
 *
 * @param {object} [opts] {width=190, title=true}
 */
export function elevatorInset(opts = {}) {
  const { width = 210, title = true } = opts;
  const h = Math.round(width * 0.74);

  /* GEO orbit radius is 6.61 Earth radii measured from the Earth's CENTRE.
     Solve for the largest Earth radius that lets the whole span fit, so the
     inset is ACTUALLY to scale rather than clamped -- otherwise the "1 px =
     N km" label below would be a lie, which is the exact failure this whole
     decision exists to avoid. */
  const GEO_RADII = 6.61;
  const padL = 24, padR = 30;
  const R = (width - padL - padR) / (1 + GEO_RADII);   /* Earth radius, px */
  const cx = padL + R;
  const cy = Math.round(h * 0.52);
  const gx = cx + GEO_RADII * R;
  const gy = cy;
  const kmPerPx = 6371 / R;
  const el = 'var(--arch-elevator)';

  const legEnd = (latDeg) => {
    const a = (-latDeg * Math.PI) / 180;          /* screen y is inverted */
    return [cx + Math.cos(a) * R, cy + Math.sin(a) * R];
  };
  const legs = SCALE_BREAK.legLatitudes.map((lat) => {
    const [x, y] = legEnd(lat);
    const isBase = lat === SCALE_BREAK.legLatitudes[0];
    return (
      `<path d="M${x.toFixed(1)},${y.toFixed(1)} L${gx.toFixed(1)},${gy.toFixed(1)}" ` +
      `stroke="${el}" stroke-width="${isBase ? 2 : 1.25}" ` +
      `stroke-dasharray="${isBase ? 'none' : '4 2.5'}" opacity="${isBase ? 1 : 0.8}"/>` +
      `<circle cx="${x.toFixed(1)}" cy="${y.toFixed(1)}" r="${isBase ? 3.4 : 2.4}" ` +
      `fill="${isBase ? 'var(--arch-terminus-ring)' : el}" stroke="var(--arch-surface)" stroke-width="1"/>` +
      /* the equatorial leg exits at the circle's rightmost point, so its
         label has to go below it rather than to its left, where it would
         land inside the Earth */
      (lat === 0
        ? `<text class="arch-label-furniture" x="${(x - 2).toFixed(1)}" y="${(y + 13).toFixed(1)}" text-anchor="middle">0°</text>`
        : `<text class="arch-label-furniture" x="${(x - 7).toFixed(1)}" y="${(y + (lat > 0 ? -7 : 13)).toFixed(1)}" ` +
          `text-anchor="end">${lat > 0 ? '+' : ''}${lat}°</text>`)
    );
  }).join('');

  return (
    `<g class="arch-elevator-inset" data-offscale="true">` +
    `<rect x="0" y="0" width="${width}" height="${h}" rx="5" fill="var(--arch-surface)" ` +
    `stroke="var(--arch-border)" stroke-width="1"/>` +
    (title
      ? `<text x="10" y="16" font-family="var(--arch-font-sans)" font-size="11" font-weight="600" ` +
        `fill="var(--arch-ink)">Elevator geometry</text>` +
        `<text class="arch-label-furniture" x="10" y="28">separate frame · own scale</text>`
      : '') +
    /* equatorial plane, for orientation */
    `<path d="M${(cx - R * 1.6).toFixed(1)},${cy} L${(gx + 14).toFixed(1)},${cy}" ` +
    `stroke="var(--arch-ink-faint)" stroke-width="0.75" stroke-dasharray="2 3"/>` +
    /* Earth */
    `<circle cx="${cx.toFixed(1)}" cy="${cy.toFixed(1)}" r="${R.toFixed(1)}" ` +
    `fill="var(--arch-land)" stroke="var(--arch-coast)" stroke-width="1"/>` +
    `<path d="M${(cx - R).toFixed(1)},${cy} a${R.toFixed(1)},${R.toFixed(1)} 0 0,0 ${(R * 2).toFixed(1)},0" ` +
    `fill="var(--arch-water)" opacity="0.5"/>` +
    legs +
    /* GEO node */
    `<circle cx="${gx.toFixed(1)}" cy="${gy.toFixed(1)}" r="5" fill="var(--arch-surface)" ` +
    `stroke="${el}" stroke-width="2"/>` +
    `<text class="arch-label-furniture" x="${gx.toFixed(1)}" y="${(gy - 10).toFixed(1)}" ` +
    `text-anchor="middle" fill="${el}">GEO</text>` +
    `<text class="arch-label-furniture" x="10" y="${(h - 20).toFixed(1)}">` +
    `base ${escapeXml(SCALE_BREAK.basePlace)} · 1 px ≈ ${Math.round(kmPerPx).toLocaleString('en-US')} km</text>` +
    `<text class="arch-label-furniture" x="10" y="${(h - 8).toFixed(1)}">` +
    `this frame IS to scale; the chart is not</text>` +
    `</g>`
  );
}


/* ===================================================================== */
/* 9. LEGEND HELPERS                                                     */
/* ===================================================================== */

/**
 * A legend row for any mark. The page agent should use this rather than
 * hand-rolling swatches, because a legend that drifts from the map is worse
 * than no legend.
 */
/**
 * A weather cell. Translucent fill, dashed edge, one colour per type, read
 * from the --arch-wx-* tokens so both themes work. The dash is the
 * off-scale-free plain dash: a weather cell IS to the map's scale.
 *
 * @param {'fog'|'wind'|'rain'|'thunderstorm'} type
 * @param {object} [opts] {active=true, selected=false}
 * @returns {{stroke:string, fill:string, fillOpacity:number, width:number, dash:string, reach:string}}
 */
export function weatherStyle(type, opts = {}) {
  const { active = true, selected = false } = opts;
  const c = `var(--arch-wx-${WEATHER_TYPES.includes(type) ? type : 'fog'})`;
  return {
    stroke: c,
    fill: c,
    fillOpacity: active ? (type === 'fog' ? 0.26 : 0.18) : 0,
    width: selected ? 2.6 : 1.8,
    dash: active ? '6 4' : '2 4',
    /* the lightning reach ring, drawn outside a thunderstorm cell */
    reach: '1.5 4',
  };
}
export const WEATHER_TYPES = ['fog', 'wind', 'rain', 'thunderstorm'];

export function legendRow(kind, key, { y = 0, width = 210 } = {}) {
  let glyph = '';
  if (kind === 'vessel')        glyph = vesselMark(key, 45, false, { size: 0.9, course: true });
  else if (kind === 'site')     glyph = siteMark(key, { size: 0.85 });
  else if (kind === 'terminal') glyph = terminalMark(key, { size: 0.85 });
  else if (kind === 'route') {
    const s = routeStyle(key);
    glyph = `<path d="M-14,0 L14,0" ${s.attrs}/>`;
  }
  return (
    `<g transform="translate(0,${y})">` +
    `<g transform="translate(20,0)">${glyph}</g>` +
    `<text class="arch-label-site" x="44" y="4">${escapeXml(LABELS[key] || key)}</text>` +
    `</g>`
  );
}


/* ===================================================================== */
/* 10. SMALL UTILITIES                                                   */
/* ===================================================================== */

function attrString(o) {
  const map = {
    stroke: 'stroke', strokeWidth: 'stroke-width', strokeDasharray: 'stroke-dasharray',
    strokeLinecap: 'stroke-linecap', strokeLinejoin: 'stroke-linejoin',
    fill: 'fill', fillOpacity: 'fill-opacity', opacity: 'opacity',
  };
  return Object.entries(o)
    .filter(([k, v]) => map[k] && v != null && !(k === 'strokeDasharray' && v === 'none'))
    .map(([k, v]) => `${map[k]}="${v}"`)
    .join(' ');
}

function escapeXml(s) {
  return String(s).replace(/[&<>"']/g, (c) =>
    ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&apos;' }[c]));
}

export default {
  TOKENS, CSS, TYPE, SCALE_BREAK, VESSEL_MODES, SITE_ROLES, TERMINAL_KINDS, LABELS,
  injectTokens, token, toElement, fontLinkTags, modeColor,
  vesselMark, siteMark, terminalMark, routeStyle, islandStyle, waterStyle,
  scaleBar, northArrow, elevatorRiser, elevatorInset, scaleBreakNote, legendRow,
  weatherStyle, WEATHER_TYPES,
};
