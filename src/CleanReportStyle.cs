// The house style kit (house.css, spy.js and menu-toggle.js), copied byte for byte by a generator script: don't
// edit by hand. clean-report.html inlines these, so the page is self-contained and loads nothing from the network.
namespace SfModCheck;

static class CleanReportStyle
{
    public const string Css = """
        /* ==========================================================================================
           house style: house.css (2026-11-29)
           Taken from the Development Hub's style, with one change chosen on 2026-11-29: the menu is
           240px wide (the hub had 220px). The group label comes from the PMT Guide (".rail .grp").
           The rules that go with it are in the style guide beside this file (STYLE-GUIDE.md).
           Keep every comment in this file free of private names, paths and commit hashes: the blocks
           below are copied, comments and all, into public pages.

           Every site is one self-contained page: copy the blocks a page needs into its <style>; never
           link to this file. Each block below says which class names and ids the page must use.

           Blocks, in order:
             1. Theme variables (light, dark by system setting, dark by data-theme)
             2. Base (box sizing, body text, links, headings, [hidden])
             3. Layout and menu (.layout, nav.toc, links, edges, lit link, focus, hover, group labels)
             4. Header (header#top, .eyebrow, h1, .lede, .byline)
             5. Panels (section.cat, plus tints for tables and code inside panels, plus .card)
             6. Richard is modding and What's new (section.cat.mods, section.cat.news)
             7. Footer
             8. Narrow screens (the menu becomes a row of chips)
             9. Smooth scrolling (only when the reader allows motion)
           ========================================================================================== */


        /* ---- 1. Theme variables ------------------------------------------------------------------
           Names used by every block below. Light is the default; dark follows the system setting
           unless the page sets data-theme="light", and data-theme="dark" forces dark.
           --h is not set here: each panel, card and menu link sets its own hue, e.g. style="--h: 215".
           --tint-th-* (table heads and code inside panels) is from the worked-example template that
           Load Order Facts and Scene Hunt share; the hub has no tables, so it has no --tint-th-*. */
        :root {
          --bg: #f5f6f8; --surface: #ffffff; --panel2: #edf0f5; --fg: #1b2130; --muted: #5b6476; --line: #dce0e8; --accent: #2f56c9;
          --side: #141925; --side-text: #c9cfdb; --side-muted: #7f889b; --side-hover: #232a3a;
          --body: system-ui, -apple-system, "Segoe UI", Roboto, sans-serif; --mono: ui-monospace, Consolas, monospace;
          --tint-s: 70%; --tint-l: 95%; --tint-bd-s: 45%; --tint-bd-l: 85%; --tint-th-s: 55%; --tint-th-l: 90%;
        }
        @media (prefers-color-scheme: dark) { :root:not([data-theme="light"]) {
          --bg: #10131a; --surface: #181c25; --panel2: #232836; --fg: #e3e7ef; --muted: #9aa3b5; --line: #2c3240; --accent: #8ea6ff;
          --side: #0b0e14; --side-text: #aab2c2; --side-muted: #6c7588; --side-hover: #1a1f2b;
          --tint-s: 28%; --tint-l: 14%; --tint-bd-s: 25%; --tint-bd-l: 24%; --tint-th-s: 25%; --tint-th-l: 20%; color-scheme: dark } }
        :root[data-theme="dark"] {
          --bg: #10131a; --surface: #181c25; --panel2: #232836; --fg: #e3e7ef; --muted: #9aa3b5; --line: #2c3240; --accent: #8ea6ff;
          --side: #0b0e14; --side-text: #aab2c2; --side-muted: #6c7588; --side-hover: #1a1f2b;
          --tint-s: 28%; --tint-l: 14%; --tint-bd-s: 25%; --tint-bd-l: 24%; --tint-th-s: 25%; --tint-th-l: 20%; color-scheme: dark }


        /* ---- 2. Base ------------------------------------------------------------------------------
           Body text is 15px with a line height of 1.6. There are no width caps on text.
           [hidden] must win over "header, section { display: grid }" below, or sections that a search
           hides stay on screen (the reference lists found this; keep it on any page that filters). */
        * { box-sizing: border-box; }
        html { background: var(--bg); }
        body { margin: 0; background: var(--bg); color: var(--fg); font: 15px/1.6 var(--body); }
        a { color: var(--accent); }
        [hidden] { display: none !important; }
        h1, h2, h3 { line-height: 1.2; text-wrap: balance; margin: 0; }
        h1 { font-size: 26px; font-weight: 650; }
        h2 { font-size: 21px; font-weight: 650; line-height: 1.3; }
        p { margin: 0; }
        li::marker { color: var(--muted); }


        /* ---- 3. Layout and menu --------------------------------------------------------------------
           Markup:
             <div class="layout">
               <nav class="toc" aria-label="Sections"><ul>
                 <li><a class="sec" href="#top">Top</a></li>
                 <li class="gap"><a class="sec edge" style="--h: 25" href="#news">What's new</a></li>
                 <li class="grp">Group label</li>
                 <li><a class="sec edge" style="--h: 215" href="#some-id">Section name <span>12</span></a></li>
                 <li><a class="sub edge" style="--h: 215" href="#a-card">An indented link</a></li>
               </ul></nav>
               <main> header#top, sections, footer </main>
             </div>
           - .edge gives a link its 4px muted edge in the hue --h; give every link but Top an edge (as the hub does).
           - .active is set by spy.js on the link of the section in view (with aria-current="location").
           - li.gap adds space above a link; li.grp is a group label (small, muted, uppercase, as in the PMT Guide).
           - <span> inside a link is a right-aligned count in mono; a.sub is an indented link.
           - main keeps the 100rem maximum the pages already have.
           - scroll-margin-top 16px: a page with a sticky search bar raises it on its sections (the
             reference lists use 76px) and then sets data-spy-line on the menu larger than every
             scroll-margin-top the page has, the narrow-screen ones included. */
        .layout { display: grid; grid-template-columns: 240px minmax(0, 1fr); min-height: 100vh; align-items: start; }
        .toc { position: sticky; top: 0; height: 100vh; overflow-y: auto; background: var(--side); color: var(--side-text);
          padding-block: 20px; padding-left: max(16px, env(safe-area-inset-left, 0px)); padding-right: 12px; }
        .toc ul { list-style: none; padding: 0; margin: 0; display: grid; gap: 1px; }
        .toc li.gap { margin-top: 10px; }
        .toc li.grp { margin: 14px 0 4px 10px; font-size: 11px; font-weight: 600; letter-spacing: .06em; text-transform: uppercase;
          color: var(--side-muted); line-height: 1.3; }
        .toc a { display: flex; justify-content: space-between; gap: 8px; padding: 6px 10px; border-radius: 4px; color: var(--side-text);
          text-decoration: none; font-size: 14px; line-height: 1.3; }
        .toc a.sub { padding-left: 20px; }
        .toc a span { color: var(--side-muted); font: 12px var(--mono); }
        .toc a:hover, .toc a:focus-visible { background: var(--side-hover); color: #fff; }
        .toc a.active { background: rgba(255,255,255,.12); color: #fff; font-weight: 600; }
        .toc a.active:hover { background: rgba(255,255,255,.18); }
        .toc a.edge { box-shadow: inset 4px 0 0 hsl(var(--h) 30% 32%); }
        /* after .active, so focus always shows on the lit link too; light blue in both themes, since the menu is dark in both */
        .toc a:focus-visible { outline: 2px solid #8ea6ff; outline-offset: 1px; }
        main { max-width: 100rem; display: grid; gap: 28px; min-width: 0;
          padding-block: 28px 64px; padding-left: max(16px, env(safe-area-inset-left, 0px)); padding-right: max(16px, env(safe-area-inset-right, 0px)); }
        header, section { display: grid; gap: 12px; min-width: 0; scroll-margin-top: 16px; }


        /* ---- 4. Header -----------------------------------------------------------------------------
           Markup: <header id="top"> <p class="eyebrow">build line</p> <h1>Title</h1> <p class="lede">...</p>
           <p class="byline">By ...</p> <p class="byline">hub line</p> (stat tiles stay as the page has them) </header> */
        header p { color: var(--muted); }
        .eyebrow { font: 12.5px/1.3 var(--mono); color: var(--muted); letter-spacing: .02em; }
        .lede { font-size: 16px; }
        .byline { font-size: 14px; }


        /* ---- 5. Panels -----------------------------------------------------------------------------
           Explainer sections only (data tables keep their plain frames, user 2026-11-29).
           Markup: <section id="..." class="cat" style="--h: 215"> <h2>Heading</h2> ... </section>
           The panel's hue must match its menu link's --h. Lists inside a panel get the house spacing.
           The table and code lines are the worked-example template's tints, for small
           tables and code inside an explainer panel; leave them out if a page has neither.
           .card: a tile inside a panel with a 5px top stripe in the panel's hue (the hub's cards). */
        section.cat { background: hsl(var(--h) var(--tint-s) var(--tint-l)); border: 1px solid hsl(var(--h) var(--tint-bd-s) var(--tint-bd-l));
          border-radius: 14px; padding: 16px 18px 18px; }
        section.cat > h2 { font-size: 21px; padding-bottom: 6px; border-bottom: 1px solid hsl(var(--h) var(--tint-bd-s) var(--tint-bd-l)); }
        section.cat ul { margin: 0; padding-left: 1.25em; display: grid; gap: 6px; }
        section.cat th, section.cat td { border-bottom-color: hsl(var(--h) var(--tint-bd-s) var(--tint-bd-l)); }
        section.cat thead th { background: hsl(var(--h) var(--tint-th-s) var(--tint-th-l)); }
        section.cat code, section.cat pre { background: hsl(var(--h) var(--tint-th-s) var(--tint-th-l)); }
        section.cat pre code { background: none; }
        .card { background: var(--surface); border: 1px solid var(--line); border-top: 5px solid hsl(var(--h) 60% 62%);
          border-radius: 10px; padding: 14px 16px; display: grid; gap: 10px; align-content: start; }


        /* ---- 6. Richard is modding and What's new ---------------------------------------------------
           Richard is modding (2026-12-03): a rose panel, hue 350, directly above What's new on every
           public page. It has no menu link (Top lands on it). The dark theme gets a brighter rose tint.
           Markup (word for word on every page):
           <section id="richards-mods" class="cat mods" style="--h: 350"> <h2>Richard is modding</h2>
             <ul> <li>Try Richard's mods at <a>Creations</a> and <a>Nexus Mods</a>.</li>
             <li>Need help with Richard's mods? Visit <a>Help Richard Help You</a>. Read Richard's <a>Public Modding Tools guide</a>.</li> </ul> </section>
           What's new: right after the Richard is modding panel, which itself comes right after the
           header (after the stat tiles where a page has them). A warm panel, hue 25,
           with the heading inside it; items newest first, each starting with a bold date.
           Markup: <section id="news" class="cat news" style="--h: 25"> <h2>What's new</h2>
             <ul> <li><strong>2026-11-29.</strong> A full sentence about the change.</li> ... </ul> </section>
           Needs block 5. The id is the page's own (the hub uses "whats-new", the reference lists "news").
           .news sets hue 25 even if the inline style is left out. */
        section.news { --h: 25; }
        section.mods { --h: 350; }
        @media (prefers-color-scheme: dark) { :root:not([data-theme="light"]) section.mods {
          --tint-s: 42%; --tint-l: 24%; --tint-bd-s: 38%; --tint-bd-l: 35%; } }
        :root[data-theme="dark"] section.mods { --tint-s: 42%; --tint-l: 24%; --tint-bd-s: 38%; --tint-bd-l: 35%; }


        /* ---- 7. Footer -----------------------------------------------------------------------------
           Centered, 12px, muted, with a top border; three <p> lines:
           who made the page (with the YouTube link), the unofficial-page and trademark sentence, and the
           link to the page's source repo. The exact wording is in the style guide. */
        footer { font-size: 12px; color: var(--muted); text-align: center; border-top: 1px solid var(--line); padding-top: 14px; display: grid; gap: 4px; }


        /* ---- 8. Narrow screens ---------------------------------------------------------------------
           At 860px and below the menu leaves the side and becomes a wrapping row of chips above the page
           (the hub's breakpoint, the same as the reference lists'). Group labels become a full-width line
           that starts a new row of chips. The 28px phone title is the sister sites'. */
        @media (max-width: 860px) {
          .layout { display: block; }
          .toc { position: static; height: auto; padding: 14px 16px; }
          .toc ul { display: flex; flex-wrap: wrap; gap: 4px; }
          .toc li.gap { margin-top: 0; }
          .toc li.grp { flex-basis: 100%; margin: 6px 0 0 2px; }
          .toc a.sub { padding-left: 10px; }
          h1 { font-size: 28px; }
          section.cat { padding: 14px 12px 16px; }
        }


        /* ---- 9. Smooth scrolling -------------------------------------------------------------------- */
        @media (prefers-reduced-motion: no-preference) { html { scroll-behavior: smooth; } }


        /* ---- 10. Hide menu ---------------------------------------------------------------------------
           For menu-toggle.js (2026-12-09). The script puts a "Hide menu" button at the top of the menu and a
           "Show menu" button at the top of main, and sets class nomenu on the root element while the menu is
           hidden. Narrow screens keep their row of chips and show neither button. */
        .menu-toggle { display: block; width: 100%; margin: 0 0 10px; padding: 6px 10px; border: 1px solid var(--side-hover); border-radius: 4px;
          background: transparent; color: var(--side-muted); font: 13px var(--body); text-align: left; cursor: pointer; }
        .menu-toggle:hover, .menu-toggle:focus-visible { background: var(--side-hover); color: var(--side-text); }
        .menu-show { display: none; justify-self: start; padding: 6px 12px; border: 1px solid var(--line); border-radius: 8px;
          background: var(--surface); color: var(--fg); font: 13px var(--body); cursor: pointer; }
        .menu-show:hover, .menu-show:focus-visible { border-color: var(--accent); }
        html.nomenu .layout { grid-template-columns: minmax(0, 1fr); }
        html.nomenu .toc { display: none; }
        html.nomenu .menu-show { display: inline-block; }
        @media (max-width: 860px) {
          .menu-toggle, .menu-show, html.nomenu .menu-show, [data-menu-toggle] { display: none; }
          html.nomenu .toc { display: block; }
        }
        """;

    public const string Spy = """
        /* Menu highlight (2026-11-29)
           Lights the menu link of the section in view. It is the same script on every Richard Presents page. Inline it in a <script> at the end of <body>;
           it has no dependencies and changes nothing but the links' "active" class and aria-current.

           Settings, as attributes on the menu element (all optional):
             data-spy="a.sec"      which links inside the menu take part (default: every a[href^="#"]). A page can use
                                   a.sec so the indented card links never light up.
             data-spy-line="100"   how far from the top of the window, in px, a section's top must reach to count as
                                   "in view" (default 100). Keep it larger than the sections' scroll-margin-top, so a
                                   menu click always lights the section it jumped to.
           The menu element is the first element with a data-spy attribute, or else the first .toc.

           window.houseSpy.refresh() asks for a fresh check. The script already rechecks after scrolling, resizing,
           an address-bar change, any change in the page's size (a search that hides rows or sections, a fold that
           opens, a chart that draws) and any change to a section's hidden, class or style attribute, so a page
           rarely needs it. */
        (function () {
          'use strict';
          // At the end of <body> it starts at once; anywhere earlier it waits for the page to be parsed.
          if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start); else start();
          function start() {
            var menu = document.querySelector('[data-spy]') || document.querySelector('.toc');
            if (!menu) return;
            var sel = menu.getAttribute('data-spy') || 'a[href^="#"]';
            var line = parseFloat(menu.getAttribute('data-spy-line'));
            if (!(line >= 0)) line = 100;
            var found;
            try { found = [].slice.call(menu.querySelectorAll(sel)); } catch (err) { return; }   // a bad selector turns it off, quietly

            function byId(raw) {   // an id as written, or as the address bar percent-encodes it
              var el = document.getElementById(raw);
              if (!el) { try { el = document.getElementById(decodeURIComponent(raw)); } catch (err) { el = null; } }
              return el;
            }
            var pairs = [], targets = [];   // pairs: each taking-part link and its section; targets: the sections, in page order
            found.forEach(function (a) {
              var href = a.getAttribute('href') || '';
              if (href.charAt(0) !== '#' || href.length < 2) return;
              var t = byId(href.slice(1));
              if (!t) return;
              pairs.push({ a: a, t: t });
              if (targets.indexOf(t) < 0) targets.push(t);
            });
            if (!targets.length) return;
            targets.sort(function (x, y) { return x.compareDocumentPosition(y) & 4 ? -1 : 1; });   // 4 = y follows x

            // A section a search or filter has hidden (display: none, on itself or a parent) has no boxes; it is never lit.
            function shown(t) { return t.getClientRects().length > 0; }

            // The section the address bar points at (a menu click, Back/Forward or a shared link sets it), if it is on screen.
            // The hash may name the section itself or anything inside it.
            function hashSection(vis) {
              var el = location.hash.length > 1 ? byId(location.hash.slice(1)) : null;
              while (el && vis.indexOf(el) < 0) el = el.parentElement;
              if (!el) return null;
              var r = el.getBoundingClientRect();
              return r.top < window.innerHeight && r.bottom > 0 ? el : null;
            }

            var current, queued = false;   // current starts undefined, so the first check always sets the links
            function update() {
              queued = false;
              var vis = targets.filter(shown), cur = null;
              if (vis.length) {
                cur = vis[0];
                for (var i = 0; i < vis.length; i++) { if (vis[i].getBoundingClientRect().top <= line) cur = vis[i]; }
                // At the very bottom the sections near the end can't reach the line: light the one the reader jumped to if it
                // is on screen, else the last one. Not when the whole page fits.
                var h = document.documentElement.scrollHeight;
                var bottom = h > window.innerHeight && Math.ceil(window.innerHeight + window.scrollY) >= h - 4;
                if (bottom) {
                  // only a jump to a section after the one at the line counts; an old jump the reader scrolled past doesn't
                  var jumped = hashSection(vis);
                  cur = jumped && vis.indexOf(jumped) > vis.indexOf(cur) ? jumped : vis[vis.length - 1];
                }
              }
              if (cur === current) return;
              current = cur;
              pairs.forEach(function (p) {
                var on = p.t === cur;
                p.a.classList.toggle('active', on);
                if (on) p.a.setAttribute('aria-current', 'location'); else p.a.removeAttribute('aria-current');
              });
            }
            function queue() { if (!queued) { queued = true; requestAnimationFrame(update); } }

            window.addEventListener('hashchange', queue);
            window.addEventListener('scroll', queue, { passive: true });
            window.addEventListener('resize', queue);
            window.addEventListener('load', queue);
            if ('ResizeObserver' in window) new ResizeObserver(queue).observe(document.body);
            if ('MutationObserver' in window) {
              var mo = new MutationObserver(queue);
              targets.forEach(function (t) { mo.observe(t, { attributes: true, attributeFilter: ['hidden', 'class', 'style'] }); });
            }
            window.houseSpy = { refresh: queue };
            update();
          }
        })();
        """;

    public const string MenuToggle = """
        /* Hide menu (2026-12-09)
           Lets the reader hide the left menu so the page gets the whole width, which helps wide tables. It adds a
           "Hide menu" button at the top of the menu (.toc) and, while the menu is hidden, a "Show menu" button at the
           top of <main>. Any other element on the page with a data-menu-toggle attribute also toggles it and shows
           "Hide menu" or "Show menu" to match. The choice is remembered for each page in localStorage when the browser
           allows it, and the page works the same without it. At 860px and below the menu is a row of chips above the
           page, so the buttons are not shown there.

           Inline it in a <script> at the end of <body>, after spy.js. It needs the "Hide menu" block of house.css.
           window.houseMenu.hide(), .show() and .toggle() let a page's own script change it. */
        (function () {
          'use strict';
          if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start); else start();
          function start() {
            var root = document.documentElement;
            var toc = document.querySelector('.layout > .toc') || document.querySelector('.toc');
            var main = document.querySelector('main');
            if (!toc || !main || window.houseMenu) return;
            var key = 'house-nomenu:' + location.pathname;
            var hideBtn = button('Hide menu', 'menu-toggle');
            var showBtn = button('Show menu', 'menu-show');
            toc.insertBefore(hideBtn, toc.firstChild);
            main.insertBefore(showBtn, main.firstChild);
            var extra = [].slice.call(document.querySelectorAll('[data-menu-toggle]'));
            extra.forEach(function (b) { b.addEventListener('click', toggle); });

            function button(text, cls) {
              var b = document.createElement('button');
              b.type = 'button';
              b.className = cls;
              b.textContent = text;
              b.addEventListener('click', function () { toggle(); (root.classList.contains('nomenu') ? showBtn : hideBtn).focus(); });
              return b;
            }
            function apply(off) {
              root.classList.toggle('nomenu', off);
              extra.forEach(function (b) {
                b.textContent = off ? 'Show menu' : 'Hide menu';
                b.setAttribute('aria-pressed', off ? 'true' : 'false');
              });
              if (window.houseSpy && window.houseSpy.refresh) window.houseSpy.refresh();
            }
            function set(off) {
              apply(off);
              try { localStorage.setItem(key, off ? '1' : '0'); } catch (err) { /* storage blocked: the choice lasts until the page is closed */ }
            }
            function toggle() { set(!root.classList.contains('nomenu')); }

            var saved = false;
            try { saved = localStorage.getItem(key) === '1'; } catch (err) { saved = false; }
            apply(saved);
            window.houseMenu = { hide: function () { set(true); }, show: function () { set(false); }, toggle: toggle };
          }
        })();
        """;
}
