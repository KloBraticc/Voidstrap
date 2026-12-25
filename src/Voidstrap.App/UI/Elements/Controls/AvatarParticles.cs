using System.Numerics;
using System.Windows.Media.Media3D;

namespace Voidstrap.UI.Elements.Controls;

internal readonly record struct AvatarSprite(Vector3 Position, float Half, Vector3 Color, bool Star);

internal sealed class AvatarParticles
{
    private const int MaxParticles = 40;

    private static readonly Dictionary<string, Profile> Profiles = new(StringComparer.Ordinal)
    {
        ["Sparkles"] = new Profile(12, 1.0f, 0.4f, 2.2f, 0.35f, 0.02f, true),
        ["Fire"] = new Profile(16, 0.9f, 2.5f, 0.6f, 0.9f, 0.1f, false),
        ["Smoke"] = new Profile(8, 2.0f, 1.2f, 0.4f, 0.5f, 1.6f, false),
        ["ParticleEmitter"] = new Profile(10, 1.5f, 1.0f, 0.5f, 0.5f, 0.3f, false),
    };

    private readonly List<Emitter> _emitters = new();

    private readonly List<AvatarSprite> _sprites = new();

    private readonly Random _random = new();

    public AvatarParticles(IReadOnlyList<AvatarEffect> effects)
    {
        foreach (AvatarEffect effect in effects)
            if (Profiles.TryGetValue(effect.Kind, out Profile? profile))
                _emitters.Add(new Emitter(effect, profile));
    }

    public IReadOnlyList<AvatarSprite> Update(float elapsed, Func<string, Matrix3D, Matrix4x4> locate)
    {
        _sprites.Clear();
        foreach (Emitter emitter in _emitters)
        {
            Profile profile = emitter.Profile;
            for (int i = emitter.Particles.Count - 1; i >= 0; i--)
            {
                Particle particle = emitter.Particles[i];
                particle.Age += elapsed;
                particle.Position += particle.Velocity * elapsed;
                if (particle.Age >= profile.Life)
                    emitter.Particles.RemoveAt(i);
            }
            emitter.Pending += elapsed * profile.Rate;
            Vector3 origin = locate(emitter.Effect.Part, emitter.Effect.Offset).Translation;
            for (; emitter.Pending >= 1f; emitter.Pending -= 1f)
            {
                if (emitter.Particles.Count >= MaxParticles)
                    continue;
                Vector3 spread = new(Spread(), Spread(), Spread());
                emitter.Particles.Add(new Particle { Position = origin + spread * 0.15f, Velocity = new Vector3(0, profile.Rise, 0) + spread * profile.Spread });
            }
            foreach (Particle particle in emitter.Particles)
            {
                float size = profile.StartSize + (profile.EndSize - profile.StartSize) * particle.Age / profile.Life;
                _sprites.Add(new AvatarSprite(particle.Position, size * 0.5f, emitter.Effect.Color, profile.Star));
            }
        }
        return _sprites;
    }

    private float Spread() => _random.NextSingle() * 2f - 1f;

    private sealed record Profile(float Rate, float Life, float Rise, float Spread, float StartSize, float EndSize, bool Star);

    private sealed class Particle
    {
        public Vector3 Position { get; set; }

        public Vector3 Velocity { get; init; }

        public float Age { get; set; }
    }

    private sealed class Emitter(AvatarEffect effect, Profile profile)
    {
        public AvatarEffect Effect { get; } = effect;

        public Profile Profile { get; } = profile;

        public List<Particle> Particles { get; } = new();

        public float Pending { get; set; }
    }
}
