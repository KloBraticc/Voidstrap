namespace Voidstrap.Integrations;

public sealed partial class SpotifyEngine
{
    private const string EqualizerScript = """
        (function () {
          if (window.top !== window || window.__vsEqualizer || !window.AudioContext) return;

          var FREQUENCIES = [31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];
          var create = AudioContext.prototype.createMediaElementSource;
          var play = HTMLMediaElement.prototype.play;
          var canPlayType = HTMLMediaElement.prototype.canPlayType;
          var gains = null, context = null, rack = null, racks = [], routed = new WeakSet(), watched = new WeakSet(), playing = new Set(), resting = 0;

          function build(owner) {
            var filters = FREQUENCIES.map(function (frequency, index) {
              var filter = owner.createBiquadFilter();
              filter.type = 'peaking';
              filter.frequency.value = frequency;
              filter.Q.value = 1.1;
              filter.gain.value = gains ? gains[index] : 0;
              return filter;
            });
            filters.reduce(function (from, to) { from.connect(to); return to; });
            racks.push(filters);
            return filters;
          }

          function route(element) {
            if (!gains || element.muted || routed.has(element) || !/^blob:/.test(element.src)) return;
            if (!context) {
              context = new AudioContext({ latencyHint: 'playback' });
              rack = build(context);
              rack[rack.length - 1].connect(context.destination);
            }
            routed.add(element);
            create.call(context, element).connect(rack[0]);
            element.canPlayType = function (type) { return /mp4|webm|ogg|flac/i.test(type) ? canPlayType.call(element, type) : ''; };
            wake();
          }

          function wake() {
            clearTimeout(resting);
            if (context && context.state !== 'running') context.resume();
          }

          function started(event) {
            playing.add(event.target);
            wake();
            route(event.target);
          }

          function stopped(event) {
            playing.delete(event.target);
            clearTimeout(resting);
            if (context && !playing.size) resting = setTimeout(function () { if (!playing.size) context.suspend(); }, 3000);
          }

          function watch(element) {
            if (watched.has(element)) return;
            watched.add(element);
            element.addEventListener('playing', started);
            ['pause', 'ended', 'emptied'].forEach(function (name) { element.addEventListener(name, stopped); });
          }

          HTMLMediaElement.prototype.play = function () {
            try {
              watch(this);
              if (routed.has(this)) wake();
              route(this);
            } catch (e) {}
            return play.apply(this, arguments);
          };

          AudioContext.prototype.createMediaElementSource = function (element) {
            var source = create.call(this, element), filters = build(this), end = filters[filters.length - 1];
            routed.add(element);
            source.connect(filters[0]);
            Object.defineProperty(end, 'mediaElement', { value: element });
            return end;
          };

          window.__vsEqualizer = {
            set: function (values) {
              gains = values;
              racks.forEach(function (filters) {
                filters.forEach(function (filter, index) { filter.gain.setTargetAtTime(gains ? gains[index] : 0, filter.context.currentTime, 0.02); });
              });
              playing.forEach(route);
              return true;
            }
          };
        })();
        """;

    private double[]? _equalizer;

    private bool _sendingEqualizer;

    public void SetEqualizer(double[]? gains)
    {
        _equalizer = gains;
        _ = SendEqualizerAsync();
    }

    private async Task SendEqualizerAsync()
    {
        const string LOG_IDENT = "SpotifyEngine::SendEqualizerAsync";
        if (!Voidstrap.Utility.Platform.IsWindows || _sendingEqualizer)
            return;
        _sendingEqualizer = true;
        try
        {
            double[]? sent;
            do
            {
                sent = _equalizer;
                await ExecuteAsync("window.__vsEqualizer ? window.__vsEqualizer.set(" + JsonSerializer.Serialize(sent) + ") : false");
            } while (!ReferenceEquals(sent, _equalizer));
        }
        catch (Exception ex) when (ex is TimeoutException || IsClosed(ex))
        {
            App.Logger.WriteWarning(LOG_IDENT, "The equalizer could not be sent to the player: " + ex.GetType().Name);
        }
        finally
        {
            _sendingEqualizer = false;
        }
    }
}
