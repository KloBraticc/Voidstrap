using Microsoft.Web.WebView2.Core;

namespace Voidstrap.Integrations;

public sealed partial class SpotifyEngine
{
    private const string BridgeMessagePrefix = "{\"spotify\":";

    private const string Bridge = """
        (function () {
          if (window.top !== window || window.__vsSpotify) return;

          var NAV = '[data-testid="global-nav-bar"]';
          var ROW = '[data-testid="tracklist-row"]';
          var CARD = '[data-encore-id="card"],[data-testid="top-result-card"]';
          var LOGIN = '[data-testid="login-button"],[data-testid="signup-button"]';
          var USER = '[data-testid="user-widget-link"],[data-testid="user-widget-avatar"]';
          var PATH = /^(?:https:\/\/open\.spotify\.com)?(?:\/intl-[a-z-]+)?\/(track|album|playlist|artist|show|episode|collection)\/([A-Za-z0-9-]+)\/?(?:[?#].*)?$/i;

          var registry = null, visit = 0, turn = 0, awake = false, watched = false, stale = new Map();
          var live = { user: null, volume: null, uri: '', liked: false, until: 0 };

          function pause(ms) { return new Promise(function (done) { setTimeout(done, ms); }); }

          function post(message) { window.chrome.webview.postMessage(JSON.stringify(message)); }

          function text(element) { return element ? (element.textContent || '').trim() : ''; }

          function toPath(value) {
            var match = PATH.exec(value || '');
            return match ? '/' + match[1].toLowerCase() + '/' + match[2] : null;
          }

          function toUri(path) { return 'spotify' + path.replace(/\//g, ':'); }

          function fromUri(uri) {
            var parts = String(uri || '').split(':');
            if (parts[1] === 'user' && parts[3] === 'playlist') return toPath('/playlist/' + parts[4]);
            if (parts[1] === 'user' && parts[3] === 'collection' && !parts[4]) return '/collection/tracks';
            if (parts[1] === 'collection') return !parts[2] || parts[2] === 'tracks' ? '/collection/tracks' : parts[2] === 'your-episodes' ? '/collection/your-episodes' : null;
            return toPath('/' + parts[1] + '/' + parts[2]);
          }

          function isSong(path) { return /^\/(track|episode)\//.test(path || ''); }

          function clock(ms) {
            var total = Math.max(0, Math.floor(ms / 1000)), hours = Math.floor(total / 3600), minutes = Math.floor(total % 3600 / 60), seconds = total % 60;
            return (hours ? hours + ':' + (minutes < 10 ? '0' : '') : '') + minutes + ':' + (seconds < 10 ? '0' : '') + seconds;
          }

          function cover(scope) {
            var images = scope ? scope.querySelectorAll('img') : [];
            for (var i = 0; i < images.length; i++) {
              var source = images[i].currentSrc || images[i].src || '';
              if (source && !/^data:/i.test(source) && !/\.gif(\?|#|$)/i.test(source) && !/equali[sz]/i.test(source)) return source;
            }
            return null;
          }

          function webImage(url) {
            if (/^spotify:image:/.test(url)) return 'https://i.scdn.co/image/' + url.slice(14);
            if (/^spotify:mosaic:/.test(url)) return 'https://mosaic.scdn.co/640/' + url.slice(15).replace(/:/g, '');
            return /^https:/.test(url) ? url : null;
          }

          function picture(item, width) {
            var owned = [item.images, item.coverArt, item.album && item.album.images].find(function (list) { return Array.isArray(list) && list.length; });
            var images = (owned || []).filter(function (image) { return image && image.url; });
            var sized = images.filter(function (image) { return image.width > 0; }).sort(function (a, b) { return a.width - b.width; });
            var best = sized.find(function (image) { return image.width >= width; }) || sized[sized.length - 1] || images[0];
            return best ? webImage(best.url) : null;
          }

          function makers(item) {
            var names = (item.artists || item.authors || []).map(function (person) { return person && person.name; }).filter(Boolean).join(', ');
            return names || [item.show, item.podcast, item.owner].map(function (source) { return source && source.name; }).find(Boolean) || item.publisher || item.authorName || '';
          }

          function rows(items) {
            return items.map(function (item) {
              var path = item && item.isPlayable !== false && !(item.playability && item.playability.playable === false) ? fromUri(item.uri) : null;
              return path && item.name ? { href: path, uid: item.uid || null, name: item.name, detail: makers(item), image: picture(item, 160) } : null;
            }).filter(Boolean);
          }

          function services() {
            if (registry) return registry;
            var node = document.querySelector(NAV) || document.querySelector('[data-testid="root"]');
            var key = node && Object.keys(node).find(function (name) { return name.indexOf('__reactFiber$') === 0; });
            for (var fiber = key ? node[key] : null; fiber; fiber = fiber.return) {
              var value = fiber.memoizedProps && fiber.memoizedProps.value;
              if (value && typeof value.resolveNoThrow === 'function') return registry = value;
            }
            return null;
          }

          function service(name, method) {
            try {
              var found = services() && registry.resolveNoThrow(Symbol.for(name));
              return found && typeof found[method] === 'function' ? found : null;
            } catch (e) {
              return null;
            }
          }

          function signedIn() {
            if (document.querySelector(LOGIN)) return false;
            return document.querySelector(USER) ? true : live.user;
          }

          function player(method) {
            var host = signedIn() === false ? null : service('PlayerAPI', method);
            if (host && !watched && typeof host.getEvents === 'function') {
              watched = true;
              host.getEvents().addListener('error', function (event) { post({ spotify: 0, fault: String(event && event.data && event.data.code || 'unknown').slice(0, 80) }); });
            }
            return host;
          }

          function refresh(uri) {
            if (live.uri !== uri) {
              live.uri = uri;
              live.liked = false;
            }
            if (live.until > Date.now()) return;
            live.until = Date.now() + 8000;
            var jobs = [], output = service('PlaybackAPI', 'getVolume'), library = service('LibraryAPI', 'contains'), account = service('UserAPI', 'getUser');
            try {
              if (output) jobs.push(output.getVolume().then(function (volume) { if (typeof volume === 'number') live.volume = volume; }));
              if (library && isSong(fromUri(uri))) jobs.push(library.contains(uri).then(function (saved) { if (live.uri === uri) live.liked = !!(saved && saved[0]); }));
              if (account && live.user === null) jobs.push(account.getUser().then(function (user) { if (user) live.user = true; }));
            } catch (e) {}
            Promise.allSettled(jobs).then(function () { live.until = 0; });
          }

          function playing(now, item) {
            var duration = now.duration || (item.duration && item.duration.milliseconds) || 0, position = now.positionAsOfTimestamp || 0;
            if (!now.isPaused && !now.isBuffering) position += (Date.now() - now.timestamp) * (typeof now.speed === 'number' ? now.speed : 1);
            position = Math.max(0, duration ? Math.min(position, duration) : position);
            return {
              exact: true,
              href: fromUri(item.uri),
              title: item.name || '',
              artist: makers(item),
              image: picture(item, 640),
              playing: !now.isPaused,
              position: clock(position),
              duration: clock(duration),
              progress: duration ? position / duration : 0,
              volume: live.volume === null ? fraction('[data-testid="volume-bar"] input[type="range"]') : live.volume,
              shuffle: !!(now.shuffle || now.smartShuffle),
              repeat: now.repeat === 2 ? 'mixed' : now.repeat === 1 ? 'true' : 'false',
              liked: live.liked
            };
          }

          function shown() {
            var widget = document.querySelector('[data-testid="now-playing-widget"]'), session = navigator.mediaSession || {}, meta = session.metadata || null;
            var art = meta && meta.artwork && meta.artwork.length ? meta.artwork[meta.artwork.length - 1].src : null;
            return {
              exact: false,
              href: null,
              title: meta && meta.title ? meta.title : text(widget && widget.querySelector('[data-testid="context-item-link"]')),
              artist: meta && meta.artist ? meta.artist : text(widget && widget.querySelector('[data-testid="context-item-info-artist"]')),
              image: art || cover(widget),
              playing: session.playbackState === 'playing',
              position: text(document.querySelector('[data-testid="playback-position"]')),
              duration: text(document.querySelector('[data-testid="playback-duration"]')),
              progress: fraction('[data-testid="playback-progressbar"] input[type="range"]'),
              volume: fraction('[data-testid="volume-bar"] input[type="range"]'),
              shuffle: shuffleOn(),
              repeat: repeatState(),
              liked: isLiked(likeButton())
            };
          }

          async function launch(host, action, wanted) {
            var mine = ++turn, events = typeof host.getEvents === 'function' ? host.getEvents() : null;
            for (var limit = Date.now() + 6000; !awake && events && typeof events.isReady === 'function' && !events.isReady() && Date.now() < limit;) await pause(150);
            awake = true;
            if (mine !== turn) return 'replaced';
            var old = host.getState(), before = old ? old.playbackId : null, astray = 0;
            await action();
            for (var until = Date.now() + 8000; ;) {
              if (mine !== turn) return 'replaced';
              var now = host.getState(), item = now && now.item, right = !!item && (item.type === 'ad' || wanted(now));
              var sounding = !!item && !now.isPaused && !now.isBuffering;
              if (right && sounding) return 'playing';
              astray = sounding && now.playbackId !== before ? astray + 1 : 0;
              if (astray > 3) return 'other';
              if (Date.now() > until) return !right ? 'silent' : now.isPaused ? 'paused' : 'playing';
              await pause(150);
            }
          }

          function launchSong(host, path) {
            var uri = toUri(path);
            return launch(host, function () {
              return host.play({ uri: uri }, { featureIdentifier: 'search', referrerIdentifier: 'search' }, {});
            }, function (now) { return now.item.uri === uri; });
          }

          async function listed(path, offset) {
            var uri = toUri(path), kind = path.split('/')[1], size = offset && kind !== 'show' ? 500 : 100, source = null, read = null;
            if (kind === 'playlist' || kind === 'show') {
              source = service(kind === 'show' ? 'ShowAPI' : 'PlaylistAPI', 'getContents');
              read = function (limit) { return source.getContents(uri, { limit: limit, offset: offset }); };
            } else if (path === '/collection/tracks') {
              source = signedIn() === false ? null : service('LibraryAPI', 'getTracks');
              read = function (limit) { return source.getTracks({ limit: limit, offset: offset }); };
            }
            if (!source) return null;
            var page = null;
            try {
              page = await read(size).catch(function () { return read(50); });
            } catch (e) {
              if (offset) throw e;
            }
            if (!page || !Array.isArray(page.items)) return null;
            var next = offset + page.items.length;
            return { items: rows(page.items), next: page.items.length && next < (page.totalLength || page.totalCount || 0) ? next : null };
          }

          function go(path) {
            visit++;
            if (location.pathname !== path) {
              stale = new Map();
              document.querySelectorAll('main a[href],main [data-testid="play-button"]').forEach(function (element) { stale.set(element, element.getAttribute('href')); });
            }
            history.pushState({}, '', path);
            dispatchEvent(new PopStateEvent('popstate', { state: {} }));
            return visit;
          }

          function renewed(selector) {
            return !stale.size || Array.from(document.querySelectorAll(selector)).some(function (link) { return stale.get(link) !== link.getAttribute('href'); });
          }

          function leftover() {
            return Array.from(document.querySelectorAll('main a[href]')).some(function (link) { return stale.get(link) === link.getAttribute('href'); });
          }

          async function settle(mine, read, arrived, empty) {
            var seen = null, calm = 0;
            for (var until = Date.now() + 12000; mine === visit && Date.now() < until;) {
              await pause(150);
              var list = arrived() ? read() : [], mark = list.map(function (row) { return row.href; }).join();
              calm = mark === seen && (mark || empty && empty()) ? calm + 1 : 0;
              seen = mark;
              if (calm > 1) return list;
            }
            return null;
          }

          async function visited(path, read, arrived, empty) {
            var mine = go(path), list = await settle(mine, read, arrived, empty);
            if (!list && mine === visit) {
              mine = go('/');
              await pause(500);
              if (mine === visit) list = await settle(mine = go(path), read, arrived, empty);
            }
            return mine === visit && list || [];
          }

          function entry(box, link, place) {
            var artists = Array.from(box.querySelectorAll('a[href]')).filter(function (other) { return /^\/artist\//.test(toPath(other.getAttribute('href')) || '') && other !== link; }).map(text).filter(Boolean);
            return {
              place: place,
              href: toPath(link.getAttribute('href')),
              uid: null,
              name: text(link) || link.title || text(box.querySelector('[data-encore-id="cardTitle"]')),
              detail: artists.length ? Array.from(new Set(artists)).join(', ') : text(box.querySelector('[data-encore-id="cardSubtitle"]')),
              image: cover(box)
            };
          }

          function shownRows() {
            var grid = document.querySelector('main [role="grid"]'), out = [];
            (grid ? grid.querySelectorAll(ROW) : []).forEach(function (box) {
              var link = Array.from(box.querySelectorAll('a[href]')).find(function (candidate) { return isSong(toPath(candidate.getAttribute('href'))); });
              var line = box.closest('[aria-rowindex]');
              if (link) out.push(entry(box, link, line ? Number(line.getAttribute('aria-rowindex')) : out.length));
            });
            if (out.length || grid) return out;
            var seen = {};
            document.querySelectorAll('main a[href]').forEach(function (link) {
              var path = toPath(link.getAttribute('href'));
              if (!/^\/episode\//.test(path || '') || seen[path] || !text(link)) return;
              seen[path] = true;
              out.push(entry(link.closest('li,[role="listitem"]') || link.parentElement, link, out.length));
            });
            return out;
          }

          async function gather(mine, first) {
            var grid = document.querySelector('main [role="grid"]'), view = grid && grid.closest('[data-overlayscrollbars-viewport]');
            var total = grid ? Number(grid.getAttribute('aria-rowcount') || 0) - 1 : 0;
            if (!view || total <= first.length) return first;
            var found = new Map(), top = view.scrollTop;
            function collect() { shownRows().forEach(function (row) { found.set(row.place, row); }); }
            collect();
            for (var idle = 0; idle < 8 && found.size < Math.min(total, 500) && mine === visit;) {
              var size = found.size;
              view.scrollTop += Math.max(200, view.clientHeight * 0.6);
              await pause(150);
              collect();
              idle = found.size === size ? idle + 1 : 0;
            }
            view.scrollTop = top;
            return Array.from(found.values()).sort(function (a, b) { return a.place - b.place; });
          }

          async function pageRows(path) {
            var uri = toUri(path), list = await visited(path, shownRows, function () {
              if (toPath(location.pathname) !== path) return false;
              var owner = document.querySelector('main [data-test-uri]');
              return owner ? owner.getAttribute('data-test-uri') === uri : renewed('main [role="grid"] a[href],main a[href*="/episode/"]');
            });
            if (list.length) list = await gather(visit, list);
            var art = /^\/album\//.test(path) ? cover(document.querySelector('main section')) : null;
            list.forEach(function (row) { row.image = row.image || art; });
            return list;
          }

          function shownResults() {
            var seen = {}, out = [];
            document.querySelectorAll('main a[href]').forEach(function (link) {
              var path = toPath(link.getAttribute('href')), box = path && !seen[path] ? link.closest(ROW + ',' + CARD) : null;
              if (!box || box.querySelector('a[href]') !== link || out.length >= 80) return;
              var row = entry(box, link, out.length);
              if (!row.name) return;
              seen[path] = true;
              out.push(row);
            });
            return out;
          }

          function sidebar() {
            var seen = {}, out = [];
            document.querySelectorAll('[id^="listrow-title-spotify:"]').forEach(function (title) {
              var uri = title.id.slice(14), path = fromUri(uri);
              if (!path || seen[path]) return;
              seen[path] = true;
              var image = null;
              for (var up = 0, box = title; up < 8 && box && !image; up++, box = box.parentElement) image = cover(box);
              out.push({ href: path, uid: null, name: text(title), detail: text(document.getElementById('listrow-subtitle-' + uri)), image: image });
            });
            return out;
          }

          async function everything(read, size, most) {
            var out = [];
            while (out.length < most) {
              var page = null;
              try {
                page = await read(size, out.length);
              } catch (e) {
                if (!out.length) throw e;
              }
              var items = page && page.items || [];
              out = out.concat(items);
              if (!items.length || out.length >= (page.totalLength || 0)) break;
            }
            return out;
          }

          function playerArea() {
            return document.querySelector('[data-testid="player-controls"]') || document.querySelector('[data-testid="now-playing-bar"]') || document.querySelector('footer') || document;
          }

          function labeled(scope, pattern) {
            return Array.from(scope.querySelectorAll('button[aria-label]')).find(function (button) { return pattern.test(button.getAttribute('aria-label') || ''); }) || null;
          }

          function shuffleButton() {
            return document.querySelector('[data-testid="control-button-shuffle"]') || labeled(playerArea(), /shuffle/i) || document.querySelector('[data-testid="general-controls"] button');
          }

          function shuffleOn() {
            var button = shuffleButton();
            if (!button) return false;
            var checked = button.getAttribute('aria-checked'), accent = '.encore-internal-color-text-bright-accent';
            if (checked) return checked === 'true';
            return button.matches(accent) || !!button.querySelector(accent) || /^(Disable|Enable Smart)/i.test(button.getAttribute('aria-label') || '');
          }

          function controlButton(id) {
            var labels = { 'control-button-playpause': /^(play|pause)$/i, 'control-button-repeat': /repeat/i, 'control-button-skip-back': /^previous/i, 'control-button-skip-forward': /^next/i };
            return document.querySelector('[data-testid="' + id + '"]') || (labels[id] ? labeled(playerArea(), labels[id]) : null);
          }

          function repeatState() {
            var button = controlButton('control-button-repeat');
            if (!button) return 'false';
            var checked = button.getAttribute('aria-checked'), label = button.getAttribute('aria-label') || '';
            if (checked) return checked;
            return /^disable/i.test(label) ? 'mixed' : /repeat one/i.test(label) ? 'true' : 'false';
          }

          function likeButton() {
            var scopes = [document.querySelector('[data-testid="now-playing-widget"]'), document.querySelector('[data-testid="now-playing-bar"]')];
            for (var i = 0; i < scopes.length; i++) {
              var button = scopes[i] && (scopes[i].querySelector('[data-testid="add-button"]') || labeled(scopes[i], /liked songs|^add to|^save to|^remove from/i));
              if (button) return button;
            }
            return null;
          }

          function isLiked(button) { return !!button && (button.getAttribute('aria-checked') === 'true' || /^Add to playlist/.test(button.getAttribute('aria-label') || '')); }

          function press(button) {
            var area = button.getBoundingClientRect(), options = { bubbles: true, cancelable: true, view: window, clientX: area.left + 2, clientY: area.top + 2, button: 0, pointerId: 1, isPrimary: true };
            button.dispatchEvent(new PointerEvent('pointerdown', options));
            button.dispatchEvent(new MouseEvent('mousedown', options));
            button.dispatchEvent(new PointerEvent('pointerup', options));
            button.dispatchEvent(new MouseEvent('mouseup', options));
            button.click();
            return true;
          }

          function spot(button) {
            if (!button) return null;
            var area = button.getBoundingClientRect();
            if (area.bottom > innerHeight || area.top < 0 || area.right > innerWidth || area.left < 0) {
              button.scrollIntoView({ block: 'nearest', inline: 'nearest' });
              area = button.getBoundingClientRect();
            }
            var x = area.left + area.width / 2, y = area.top + area.height / 2;
            var hit = area.width > 0 && x >= 0 && y >= 0 && x < innerWidth && y < innerHeight ? document.elementFromPoint(x, y) : null;
            return hit && (hit === button || button.contains(hit)) ? { x: x, y: y } : { pressed: press(button) };
          }

          function fraction(selector) {
            var range = document.querySelector(selector);
            if (!range) return 0;
            var low = Number(range.min || 0), high = Number(range.max || 1);
            return high > low ? (Number(range.value) - low) / (high - low) : 0;
          }

          function setRange(selector, value) {
            var range = document.querySelector(selector);
            if (!range) return false;
            var low = Number(range.min || 0), high = Number(range.max || 1);
            Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(range, String(low + (high - low) * value));
            range.dispatchEvent(new Event('input', { bubbles: true }));
            range.dispatchEvent(new Event('change', { bubbles: true }));
            return true;
          }

          window.__vsSpotify = {
            call: function (id, name, args) {
              var self = this;
              function answer(result) { post(Object.assign({ spotify: id }, result)); }
              new Promise(function (done) { done(self[name].apply(self, args)); }).then(function (value) {
                answer({ value: value === undefined ? null : value });
              }, function (error) {
                answer({ error: String(error && error.message || error).slice(0, 160) });
              });
              return true;
            },
            missingEncryptedMedia: function () { return typeof navigator.requestMediaKeySystemAccess !== 'function'; },
            state: function () {
              if (!document.querySelector(NAV)) return null;
              var host = player('getState'), now = host ? host.getState() : null, item = now && now.item ? now.item : null;
              refresh(item ? item.uri : '');
              var result = item ? playing(now, item) : shown();
              result.signedIn = signedIn();
              return result;
            },
            library: async function (fallback) {
              if (!document.querySelector(NAV)) return null;
              if (signedIn() === false) return [];
              var source = service('LibraryAPI', 'getContents');
              if (!source) return fallback ? sidebar() : null;
              var opened = [], found = [];
              for (var depth = 0; depth < 5; depth++) {
                found = await everything(function (limit, offset) {
                  return source.getContents({ limit: limit, offset: offset, expandedFolders: opened, likedSongsInclusionMode: 'include-if-not-empty', yourEpisodesInclusionMode: 'include-if-not-empty' });
                }, 50, 1000);
                var closed = found.filter(function (item) { return item && item.type === 'folder' && opened.indexOf(item.uri) < 0; }).map(function (item) { return item.uri; });
                if (!closed.length) break;
                opened = opened.concat(closed);
              }
              return rows(found);
            },
            search: function (query) {
              return visited('/search/' + encodeURIComponent(query), shownResults, function () {
                return /\/search\//.test(location.pathname) && renewed('main a[href]');
              }, function () {
                return !leftover() && text(document.querySelector('main')).toLowerCase().indexOf(query.toLowerCase()) >= 0;
              });
            },
            open: async function (path, offset) {
              var list = await listed(path, offset);
              return list || { items: offset ? [] : await pageRows(path), next: null };
            },
            queue: function () {
              var host = player('getQueue'), list = host && host.getQueue();
              return list ? rows([list.current].concat(list.queued || [], list.nextUp || [])) : [];
            },
            start: async function (path, uid, list) {
              var host = player('play'), uri = toUri(path), source = list ? toUri(list) : uri, kind = source.split(':')[1];
              if (!host) return 'missing';
              var now = isSong(path) ? host.getState() : null, same = now && now.item && now.item.uri === uri && (!uid || now.item.uid === uid);
              if (same && (!list || fromUri(now.context && now.context.uri) === list)) {
                turn++;
                if (now.isPaused) await host.resume();
                return 'playing';
              }
              if (!list && isSong(path)) return launchSong(host, path);
              var options = list ? { skipTo: uid ? { uri: uri, uid: uid } : { uri: uri } } : {};
              var outcome = await launch(host, function () {
                return host.play({ uri: source }, { featureIdentifier: kind, referrerIdentifier: kind }, options);
              }, function (now) { return list ? now.item.uri === uri : fromUri(now.context && now.context.uri) === path; });
              return list && (outcome === 'other' || outcome === 'silent') ? launchSong(host, path) : outcome;
            },
            jump: async function (path, uid) {
              var host = player('skipToNext'), uri = toUri(path), now = host && host.getState(), queue = host && host.getQueue();
              if (!host) return 'missing';
              if (now && now.item && now.item.uri === uri && (!uid || now.item.uid === uid)) {
                turn++;
                if (now.isPaused) await host.resume();
                return 'playing';
              }
              var waiting = queue ? (queue.queued || []).concat(queue.nextUp || []) : [];
              var target = waiting.find(function (item) { return item.uri === uri && (!uid || item.uid === uid); });
              var outcome = target ? await launch(host, function () { return host.skipToNext({ uri: uri, uid: target.uid }); }, function (state) { return state.item.uri === uri; }) : 'other';
              return outcome === 'other' || outcome === 'silent' ? launchSong(host, path) : outcome;
            },
            hold: async function (quiet) {
              var host = player('pause'), now = host && host.getState();
              if (!host) return 'missing';
              turn++;
              if (now && quiet && !now.isPaused) await host.pause();
              if (now && !quiet && now.isPaused) await host.resume();
              return 'done';
            },
            command: async function (id) {
              var host = player('pause'), now = host && host.getState();
              if (!now) return 'missing';
              turn++;
              if (id === 'control-button-playpause') await (now.isPaused ? host.resume() : host.pause());
              else if (id === 'control-button-skip-back') await host.skipToPrevious();
              else if (id === 'control-button-skip-forward') await host.skipToNext();
              else if (id === 'control-button-repeat') {
                var rules = now.restrictions || {}, next = now.repeat || 0;
                do {
                  next = (next + 1) % 3;
                } while (next === 1 && rules.canToggleRepeatContext === false || next === 2 && rules.canToggleRepeatTrack === false);
                await host.setRepeat(next);
              } else return 'missing';
              return 'done';
            },
            shuffle: async function () {
              var host = player('setShuffle'), now = host && host.getState(), modes = service('ShuffleAPI', 'setShuffle');
              if (!now) return 'missing';
              var on = !!(now.shuffle || now.smartShuffle), list = now.context && now.context.uri;
              await (modes && list ? modes.setShuffle(list, on ? 0 : 1) : host.setShuffle(!on));
              return 'done';
            },
            like: async function () {
              var host = player('getState'), now = host && host.getState(), library = service('LibraryAPI', 'contains'), uri = now && now.item ? now.item.uri : '';
              if (!library || !isSong(fromUri(uri))) return 'missing';
              var saved = await library.contains(uri), liked = !!(saved && saved[0]);
              await (liked ? library.remove({ uris: [uri] }) : library.add({ uris: [uri] }));
              if (live.uri === uri) live.liked = !liked;
              return 'done';
            },
            seek: function (value) {
              var host = player('seekTo'), now = host && host.getState();
              if (!now || !now.duration) return setRange('[data-testid="playback-progressbar"] input[type="range"]', value);
              host.seekTo(Math.round(now.duration * value)).catch(function () {});
              return true;
            },
            volume: function (value) {
              var output = signedIn() === false ? null : service('PlaybackAPI', 'setVolume');
              if (!output) return setRange('[data-testid="volume-bar"] input[type="range"]', value);
              live.volume = value;
              output.setVolume(value).catch(function () {});
              return true;
            },
            shuffleSpot: function () { return spot(shuffleButton()); },
            controlSpot: function (id) { return spot(controlButton(id)); },
            likeSpot: function () {
              var button = likeButton();
              return isLiked(button) ? { pressed: false } : spot(button);
            },
            go: go,
            playPage: function (path, name, settled) {
              if (toPath(location.pathname) !== path) return false;
              var bar = document.querySelector('main [data-testid="action-bar-row"]'), button = bar ? bar.querySelector('[data-testid="play-button"]') : null;
              if (!button && !bar && settled && !/^\/(track|album|playlist|collection)\//.test(path)) button = document.querySelector('main [data-testid="play-button"]');
              if (!button || stale.has(button) && !(settled && text(document.querySelector('main h1')) === name)) return false;
              var session = navigator.mediaSession || {}, current = session.playbackState === 'playing' && session.metadata ? session.metadata.title : null;
              if (current !== name && !/^Pause/i.test(button.getAttribute('aria-label') || '')) button.click();
              return true;
            }
          };

          var loadedAt = 0;
          (function announce() {
            if (!loadedAt && document.readyState === 'complete') loadedAt = Date.now();
            if (document.querySelector(NAV) || loadedAt && Date.now() - loadedAt > 3000) post({ spotify: 0, ready: true });
            else setTimeout(announce, 30);
          })();
        })();
        """;

    private readonly Dictionary<int, TaskCompletionSource<JsonElement?>> _calls = new();

    private int _callId;

    private void Core_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        const string LOG_IDENT = "SpotifyEngine::Core_WebMessageReceived";
        try
        {
            string message = e.TryGetWebMessageAsString();
            if (!e.Source.StartsWith(PlayerUrl, StringComparison.Ordinal) || !message.StartsWith(BridgeMessagePrefix, StringComparison.Ordinal))
                return;
            using JsonDocument document = JsonDocument.Parse(message);
            if (Text(document.RootElement, "fault") is { } fault)
                App.Logger.WriteWarning(LOG_IDENT, "Spotify reported a playback problem: " + fault);
            if (Flag(document.RootElement, "ready"))
                _ready?.TrySetResult();
            if (
                document.RootElement.TryGetProperty("spotify", out JsonElement id)
                && id.TryGetInt32(out int call)
                && _calls.Remove(call, out TaskCompletionSource<JsonElement?>? waiting)
            )
                waiting.TrySetResult(document.RootElement.Clone());
        }
        catch (Exception ex) when (ex is ArgumentException or JsonException or InvalidOperationException) { }
    }

    private void DropCalls()
    {
        foreach (TaskCompletionSource<JsonElement?> waiting in _calls.Values)
            waiting.TrySetResult(null);
        _calls.Clear();
    }

    private async Task<JsonElement?> CallAsync(string name, TimeSpan limit, params object?[] arguments)
    {
        const string LOG_IDENT = "SpotifyEngine::CallAsync";
        if (_starting is { } starting)
            await starting;
        if (_controller == null)
            return null;
        int id = ++_callId;
        TaskCompletionSource<JsonElement?> waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _calls[id] = waiting;
        try
        {
            string script = $"window.__vsSpotify ? window.__vsSpotify.call({id.ToString(CultureInfo.InvariantCulture)},{JsonSerializer.Serialize(name)},{JsonSerializer.Serialize(arguments)}) : false";
            if (await ExecuteAsync(script) != "true")
                return null;
            if (await waiting.Task.WaitAsync(limit) is not { } answer)
                return null;
            if (Text(answer, "error") is { } error)
            {
                App.Logger.WriteWarning(LOG_IDENT, $"The player page could not do {name}: {error}");
                return null;
            }
            return answer.TryGetProperty("value", out JsonElement value) && value.ValueKind != JsonValueKind.Null ? value : null;
        }
        catch (TimeoutException)
        {
            App.Logger.WriteWarning(LOG_IDENT, $"The player page did not answer {name} in time");
            return null;
        }
        catch (Exception ex) when (IsClosed(ex))
        {
            App.Logger.WriteWarning(LOG_IDENT, $"The player page could not be asked for {name}: {ex.GetType().Name}");
            return null;
        }
        finally
        {
            _calls.Remove(id);
        }
    }

    private async Task<string?> AskAsync(string name, TimeSpan limit, params object?[] arguments) =>
        await CallAsync(name, limit, arguments) is { ValueKind: JsonValueKind.String } answer ? answer.GetString() : null;

    private async Task<string> ExecuteAsync(string script)
    {
        CoreWebView2Controller? controller = _controller;
        if (controller == null)
            return "null";
        try
        {
            return await controller.CoreWebView2.ExecuteScriptAsync(script).WaitAsync(ControlLimit);
        }
        catch (TimeoutException)
        {
            if (ReferenceEquals(_controller, controller))
                _ = RestartIfHungAsync(DateTime.UtcNow - _lastAudioAt < RecentAudio);
            throw;
        }
    }

    private async Task<JsonDocument?> RunAsync(string expression)
    {
        const string LOG_IDENT = "SpotifyEngine::RunAsync";
        if (_controller == null)
            return null;
        try
        {
            string json = await ExecuteAsync("window.__vsSpotify ? JSON.stringify(window.__vsSpotify." + expression + ") : null");
            if (string.IsNullOrEmpty(json) || json == "null")
                return null;
            string? inner = JsonSerializer.Deserialize<string>(json);
            return inner is null or "null" ? null : JsonDocument.Parse(inner);
        }
        catch (Exception ex) when (ex is JsonException or TimeoutException || IsClosed(ex))
        {
            App.Logger.WriteWarning(LOG_IDENT, "A player request failed: " + ex.GetType().Name);
            return null;
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Flag(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;

    private static double Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : 0;

    private static List<SpotifyItem> ReadItems(JsonElement? list)
    {
        List<SpotifyItem> items = [];
        if (list is not { ValueKind: JsonValueKind.Array } entries)
            return items;
        foreach (JsonElement entry in entries.EnumerateArray())
        {
            if (Text(entry, "href") is { } href && href.StartsWith('/') && Text(entry, "name") is { Length: > 0 } name)
                items.Add(new SpotifyItem(href, name, Text(entry, "detail") ?? "", Text(entry, "image"), Uid: Text(entry, "uid")));
        }
        return items;
    }
}
