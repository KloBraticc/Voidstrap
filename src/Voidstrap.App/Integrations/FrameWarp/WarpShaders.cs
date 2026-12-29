namespace Voidstrap.Integrations.FrameWarp
{
    internal static class WarpShaders
    {
        private const string Common = """
            cbuffer Params : register(b0)
            {
                float4 work;
                float4 level;
                float4 grid;
                float4 args;
            };

            cbuffer Camera : register(b1)
            {
                float4 lens;
                float4 guess;
                float4 last;
                float4 full;
                float4 plate;
                float4 orbit;
                float4 drift;
            };

            static float view = lens.x;

            SamplerState lin : register(s0);
            SamplerState pnt : register(s1);

            float3 rotated(float3 r, float3 w)
            {
                float a2 = dot(w, w), a = sqrt(a2);
                float s = a > 1e-3 ? sin(a) / a : 1 - a2 / 6;
                float c = a > 1e-3 ? (1 - cos(a)) / a2 : 0.5 - a2 / 24;
                float3 k = cross(w, r);
                return r + s * k + c * cross(w, k);
            }

            float2 ray(float2 p)
            {
                return (p - work.xy * 0.5) / view;
            }

            float2 placed(float2 p, float4 turn, float3 step, float near)
            {
                float3 r = rotated(float3(ray(p), 1), turn.xyz) + near * step;
                return work.xy * 0.5 + view * (1 + turn.w) * r.xy / max(r.z, 0.05);
            }

            float2 placedFull(float2 p, float4 turn, float3 step, float near)
            {
                float3 r = rotated(float3((p - full.xy * 0.5) / lens.y, 1), turn.xyz) + near * step;
                return full.xy * 0.5 + lens.y * (1 + turn.w) * r.xy / max(r.z, 0.05);
            }

            float2 cellUv(float2 p)
            {
                return p * 0.25 * grid.zw;
            }

            float2 cellUvFull(float2 p)
            {
                return p * lens.z * 0.25 * grid.zw;
            }

            float spread(float2 r, float3 W)
            {
                return max(W.x * r.x * r.x + 2 * W.y * r.x * r.y + W.z * r.y * r.y, 0);
            }

            float parted(float frozen, float moved)
            {
                return 1 - saturate(frozen) / (1 + moved * 8);
            }

            float2 applied(float3 W, float2 r)
            {
                return float2(W.x * r.x + W.y * r.y, W.y * r.x + W.z * r.y);
            }

            """;

        public const string Fill = """
            cbuffer Params : register(b0)
            {
                float4 work;
                float4 level;
                float4 grid;
                float4 args;
            };

            SamplerState lin : register(s0);
            Texture2D<float4> known : register(t0);
            Texture2D<float4> coarse : register(t1);
            RWTexture2D<float4> image : register(u0);

            [numthreads(8, 8, 1)]
            void CSGather(uint3 id : SV_DispatchThreadID)
            {
                int2 low = int2(floor(id.xy * args.xy + args.zw));
                float4 sum = 0;
                [loop] for (int k = 0; k < 16; k++)
                {
                    int2 p = low + int2(k & 3, k >> 2);
                    if (any(p < 0) || any(p >= int2(grid.xy))) continue;
                    float4 c = known[p];
                    sum += float4(c.rgb, 1) * smoothstep(0.4, 0.5, c.a);
                }
                image[id.xy] = float4(sum.rgb / max(sum.a, 1e-3), sum.a / 16);
            }

            [numthreads(8, 8, 1)]
            void CSDown(uint3 id : SV_DispatchThreadID)
            {
                float4 sum = 0;
                [loop] for (int k = 0; k < 4; k++)
                {
                    int2 p = id.xy * 2 + int2(k & 1, k >> 1);
                    if (any(p >= int2(grid.xy))) continue;
                    float4 c = known[p];
                    sum += float4(c.rgb * c.a, c.a);
                }
                image[id.xy] = float4(sum.rgb / max(sum.a, 1e-3), saturate(sum.a * 0.5));
            }

            [numthreads(8, 8, 1)]
            void CSUp(uint3 id : SV_DispatchThreadID)
            {
                float2 uv = (id.xy + 0.5) * level.zw;
                float3 around = 0;
                [loop] for (int k = 0; k < 4; k++) around += coarse.SampleLevel(lin, uv + (float2(k & 1, k >> 1) - 0.5) * grid.zw, 0).rgb * 0.25;
                float4 own = known[id.xy];
                image[id.xy] = float4(lerp(around, own.rgb, own.a), 1);
            }

            Texture2D<float4> blurs[6] : register(t0);

            float4 PSFill(float4 pos : SV_Position) : SV_Target
            {
                float2 p = pos.xy * args.xy - args.zw, q = clamp(p, 0, level.xy);
                float blur = min(log2(1 + length(p - q) * 0.3), 4.99);
                float3 c = 0;
                [unroll] for (int k = 0; k < 6; k++) c += saturate(1 - abs(blur - k)) * blurs[k].SampleLevel(lin, q * level.zw, 0).rgb;
                return float4(c, 1);
            }
            """;

        public const string Motion =
            Common
            + """
                #define THREADS 128
                #define PARTS 12
                #define STATS 11
                #define COLUMNS 8
                #define NOISE 0.09
                #define LOOSE 0.25
                #define ROUNDS 9
                #define SAMPLES 240
                #define TRIES 4
                #define SMOOTH 0.1
                #define SMOOTHER 0.5
                #define GRAIN 0.000015
                #define FREE 0.02
                #define PROVEN 6
                #define GARBAGE 0.9

                struct Equations
                {
                    float4 part[PARTS];
                };

                groupshared float4 pool[THREADS * PARTS];
                groupshared uint topVote;
                groupshared float4 turn;
                groupshared float3 step;
                groupshared float raised;
                groupshared float2 state;

                static float3 due = guess.xyz;
                static float2 firm = float2(guess.w, last.x);
                static float3 centre = orbit.xyz;
                static float3 slid = drift.xyz;
                static float3x3 pose;
                static float3 ahead;

                float2 sure()
                {
                    return guess.w > 0 ? float2(last.w, orbit.w) : firm;
                }

                void aim(float3 w)
                {
                    float a2 = dot(w, w), a = sqrt(a2);
                    float3 k = w * (a > 1e-3 ? sin(a) / a : 1 - a2 / 6), c = w * (a > 1e-3 ? (1 - cos(a)) / a2 : 0.5 - a2 / 24);
                    float d = 1 - dot(c, w);
                    pose = float3x3(c.x * w, c.y * w, c.z * w) + float3x3(d, -k.z, k.y, k.z, d, -k.x, -k.y, k.x, d);
                    ahead = float3(pose[0].z, pose[1].z, pose[2].z);
                }

                float2 columns(float2 p, float zoom, float3 t, float near, out float2 J[COLUMNS])
                {
                    float2 a = ray(p);
                    float3 r = float3(dot(pose[0].xy, a), dot(pose[1].xy, a), dot(pose[2].xy, a)) + ahead, s = r + near * t;
                    float iz = 1 / max(s.z, 0.05), f = view * (1 + zoom), g = f * iz;
                    float2 u = s.xy * iz;
                    J[0] = g * float2(-u.x * r.y, -r.z - u.y * r.y);
                    J[1] = g * float2(r.z + u.x * r.x, u.y * r.x);
                    J[2] = g * float2(-r.y, r.x);
                    J[3] = f * u;
                    J[4] = float2(g, 0);
                    J[5] = float2(0, g);
                    J[6] = -g * u;
                    J[7] = g * (t.xy - u * t.z);
                    return work.xy * 0.5 + f * u;
                }

                void add(inout Equations e, float a[COLUMNS], float r, float w)
                {
                    float4 t = float4(a[0], a[1], a[2], a[3]), u = float4(a[4], a[5], a[6], a[7]);
                    e.part[0] += w * a[0] * t;
                    e.part[1] += w * a[0] * u;
                    e.part[2] += w * a[1] * float4(t.yzw, u.x);
                    e.part[3] += w * float4(a[1] * u.yzw, a[2] * a[2]);
                    e.part[4] += w * a[2] * float4(a[3], u.xyz);
                    e.part[5] += w * float4(a[2] * a[7], a[3] * float3(a[3], u.xy));
                    e.part[6] += w * float4(a[3] * u.zw, a[4] * u.xy);
                    e.part[7] += w * float4(a[4] * u.zw, a[5] * u.yz);
                    e.part[8] += w * float4(a[5] * a[7], a[6] * u.zw, a[7] * a[7]);
                    e.part[9] += w * r * t;
                    e.part[10] += w * r * u;
                }

                void gather(uint thread, Equations e)
                {
                    [unroll] for (int k = 0; k < PARTS; k++) pool[thread * PARTS + k] = e.part[k];
                    GroupMemoryBarrierWithGroupSync();
                    if (thread < 8 * PARTS)
                    {
                        float4 sum = 0;
                        [loop] for (uint i = thread; i < THREADS * PARTS; i += 8 * PARTS) sum += pool[i];
                        pool[thread] = sum;
                    }
                    GroupMemoryBarrierWithGroupSync();
                }

                Equations gathered()
                {
                    Equations e;
                    [unroll] for (int k = 0; k < PARTS; k++)
                        e.part[k] = pool[k] + pool[k + PARTS] + pool[k + 2 * PARTS] + pool[k + 3 * PARTS] + pool[k + 4 * PARTS] + pool[k + 5 * PARTS] + pool[k + 6 * PARTS] + pool[k + 7 * PARTS];
                    return e;
                }

                void solve(Equations e, float4 m, float3 t, float lift, float units, bool carried, float wanted, bool zooming, out float4 dm, out float3 dt, out float dl, out float3 doubt)
                {
                    float4 M[24];
                    [unroll] for (int r = 0; r < 8; r++)
                    {
                        [unroll] for (int s = 0; s < 8; s++)
                        {
                            int low = min(r, s), at = low * (15 - low) / 2 + max(r, s);
                            M[r * 3 + (s >> 2)][s & 3] = e.part[at >> 2][at & 3];
                        }
                        M[r * 3 + 2] = float4(e.part[9 + (r >> 2)][r & 3], r == 0, r == 1, 0);
                    }
                    float size = M[0].x + M[3].y + 1e-3;
                    float stiff[8] = { 1e-6 * size, 1e-6 * size, 0.002 * size, (zooming ? 1e-4 : 0.02) * size, 1e-4 * size, 1e-4 * size, 1e-4 * size, carried ? last.y * units : 1e6 * size };
                    float now[8] = { m.x, m.y, m.z, m.w, t.x, t.y, t.z, lift - (carried ? wanted : 0) };
                    [unroll] for (int n = 0; n < 8; n++)
                    {
                        M[n * 3 + (n >> 2)][n & 3] += stiff[n];
                        M[n * 3 + 2].x -= stiff[n] * now[n];
                    }
                    float3 course = dot(due, due) > 1e-10 ? normalize(due) : 0, gap = due - m.xyz;
                    float2 hint = firm * units;
                    float3 pull = hint.y * gap + (hint.x - hint.y) * dot(course, gap) * course;
                    [unroll] for (int g = 0; g < 3; g++)
                    {
                        M[g * 3].xyz += (hint.x - hint.y) * course[g] * course;
                        M[g * 3][g] += hint.y;
                        M[g * 3 + 2].x += pull[g];
                    }
                    if (carried)
                    {
                        float3 off = slid + cross(centre, m.xyz) - t;
                        float hold = drift.w * units / (1 + dot(off, off) * drift.w * 0.02);
                        float3 C[3] = { hold * float3(0, -centre.z, centre.y), hold * float3(centre.z, 0, -centre.x), hold * float3(-centre.y, centre.x, 0) };
                        [unroll] for (int u = 0; u < 3; u++)
                        {
                            float3 across = float3(C[0][u], C[1][u], C[2][u]);
                            M[u * 3 + 2].x -= dot(across, off);
                            M[u * 3 + 1].xyz -= across;
                            M[u * 3].xyz += across.x * float3(0, -centre.z, centre.y) + across.y * float3(centre.z, 0, -centre.x) + across.z * float3(-centre.y, centre.x, 0);
                            M[u * 3 + 14].x += hold * off[u];
                            M[u * 3 + 13][u] += hold;
                            M[u * 3 + 12].xyz -= C[u];
                        }
                    }
                    float own[8];
                    [unroll] for (int d = 0; d < 8; d++) own[d] = max(M[d * 3 + (d >> 2)][d & 3], 1e-3 * size);
                    [loop] for (uint i = 0; i < 8; i++)
                    {
                        uint part = i >> 2;
                        float4 pick = uint4(0, 1, 2, 3) == (i & 3);
                        float inv = 1 / max(dot(M[i * 3 + part], pick), 1e-6 * own[i]);
                        float4 first = M[i * 3] * inv, second = M[i * 3 + 1] * inv, third = M[i * 3 + 2] * inv;
                        [loop] for (uint j = 0; j < 8; j++)
                        {
                            float f = j == i ? 0 : dot(M[j * 3 + part], pick), keep = j != i;
                            M[j * 3] = keep * M[j * 3] + (j == i ? 1 : -f) * first;
                            M[j * 3 + 1] = keep * M[j * 3 + 1] + (j == i ? 1 : -f) * second;
                            M[j * 3 + 2] = keep * M[j * 3 + 2] + (j == i ? 1 : -f) * third;
                        }
                    }
                    dm = float4(M[2].x, M[5].x, M[8].x, M[11].x);
                    dt = float3(M[14].x, M[17].x, M[20].x);
                    dl = M[23].x;
                    doubt = float3(M[2].y, M[5].y, M[5].z);
                }

                Texture2D<float> refLuma : register(t0);
                Texture2D<float4> flowNow : register(t1);
                Texture2D<float2> nearBefore : register(t2);
                RWTexture2D<float4> tensorOut : register(u0);
                RWTexture2D<float2> nearOut : register(u1);

                [numthreads(8, 8, 1)]
                void CSTensor(uint3 id : SV_DispatchThreadID)
                {
                    int2 corner = int2(id.xy) * 4 - 2;
                    float3 t = 0;
                    [unroll] for (int i = 0; i < 16; i++)
                    {
                        float4 g = refLuma.GatherRed(lin, (corner + int2(i & 3, i >> 2) * 2 + 1) * level.zw);
                        float2 d = 0.5 * float2(g.y + g.z - g.x - g.w, g.x + g.y - g.z - g.w);
                        t += float3(d.x * d.x, d.x * d.y, d.y * d.y);
                    }
                    t /= 16;
                    tensorOut[id.xy] = float4(t / (t.x + t.z + 0.0001), t.x + t.z);
                    float2 gone = (id.xy + 0.5) * 4 + flowNow[id.xy].xy;
                    float2 old = nearBefore.SampleLevel(lin, cellUv(gone), 0);
                    nearOut[id.xy] = any(gone < 0) || any(gone > work.xy) ? float2(old.x, 0) : old;
                }

                RWTexture2D<float4> flowOut : register(u0);

                [numthreads(8, 8, 1)]
                void CSForesee(uint3 id : SV_DispatchThreadID)
                {
                    float2 p = (id.xy + 0.5) * 4;
                    float near = nearBefore.SampleLevel(lin, cellUv(placed(p, float4(due, 0), 0, 0)), 0).x;
                    flowOut[id.xy] = float4(placed(p, float4(due, 0), slid + cross(centre, due), near) - p, 0, 0);
                }

                Texture2D<float4> flowIn : register(t0);
                Texture2D<float4> tensorIn : register(t1);
                Texture2D<float> frozenIn : register(t2);
                Texture2D<float2> nearIn : register(t3);
                Texture2D<float4> before : register(t4);
                RWTexture2D<float4> fitOut : register(u0);

                static bool fresh, even;

                float2 usualNear(uint row)
                {
                    float2 all = 0;
                    [loop] for (uint i = 0; i < 12; i++)
                    {
                        float2 near = nearIn[uint2((i + 0.5) / 12 * grid.x, row)];
                        all += float2(near.x * near.y, near.y);
                    }
                    return float2((all.x + 0.05) / (all.y + 0.05), min(all.y / 12, 1));
                }

                bool readCell(uint n, out float2 p, out float2 f, out float3 W, out float2 near)
                {
                    uint2 cell = uint2(n % uint(grid.x), n / uint(grid.x));
                    p = (cell + 0.5) * 4;
                    float4 v = flowIn[cell];
                    near = even ? usualNear(cell.y) : fresh ? float2(1, 0) : nearIn[cell];
                    f = v.xy;
                    float trust = saturate(1.25 - v.z * 12);
                    float2 edge = min(p + f, work.xy - p - f);
                    if (min(edge.x, edge.y) < 4) trust = 0;
                    W = tensorIn[cell].xyz;
                    W *= trust * parted(frozenIn[cell] * 2, spread(f, W));
                    return W.x + W.z > 1e-3;
                }

                float random(uint n)
                {
                    n = (n ^ 61) ^ (n >> 16);
                    n *= 9;
                    n ^= n >> 4;
                    n *= 0x27d4eb2d;
                    n ^= n >> 15;
                    return n / 4294967296.0;
                }

                float4 proposal(uint k, uint total)
                {
                    if (k < 4) return k == 0 ? 0 : float4(guess.xyz, 0);
                    if (k < 6) return before[uint2(0, 0)];
                    float best = 0;
                    float4 m = 0;
                    [loop] for (uint i = 0; i < 6; i++)
                    {
                        float2 p, f, z;
                        float3 W;
                        readCell(min(uint(random(k * 16 + i) * total), total - 1), p, f, W, z);
                        float strength = W.x * W.z - W.y * W.y;
                        if (strength <= best) continue;
                        best = strength;
                        float2 u = ray(p);
                        float a = -u.x * u.y, b = 1 + u.x * u.x, c = -1 - u.y * u.y;
                        float d = a * -a - b * c;
                        float2 t = f / view;
                        m = float4((t.x * -a - b * t.y) / d, (a * t.y - c * t.x) / d, 0, 0);
                    }
                    return m;
                }

                void searchTurn(uint thread, uint total)
                {
                    float4 m = proposal(thread, total);
                    float votes = 0, all = 1e-3;
                    [loop] for (uint k = 0; k < SAMPLES; k++)
                    {
                        float2 p, f, z;
                        float3 W;
                        if (!readCell(min(uint((k + 0.5) / SAMPLES * total), total - 1), p, f, W, z)) continue;
                        float size = W.x + W.z;
                        votes += size * max(1 / (1 + spread(p + f - placed(p, m, 0, 0), W) / 1.5), 0.8 / (1 + spread(f, W) * 4));
                        all += size;
                    }
                    if (thread >= 1 && thread < 4 && guess.w > 0) votes *= 1.1;
                    InterlockedMax(topVote, (uint(saturate(votes / all / 1.2) * 4194303) << 8) | thread);
                    GroupMemoryBarrierWithGroupSync();
                    if ((topVote & 255) == thread)
                    {
                        turn = m;
                        step = 0;
                    }
                    GroupMemoryBarrierWithGroupSync();
                }

                void searchStep(uint thread, uint total)
                {
                    float2 hold = firm * SAMPLES / (total * view * view);
                    float3 course = dot(due, due) > 1e-10 ? normalize(due) : 0;
                    float high = (thread + 0.5) / THREADS, around = thread * 2.39996323, wide = sqrt(1 - high * high);
                    float3 t = float3(cos(around) * wide, sin(around) * wide, high), w = 0;
                    float limit = 40, votes = 0, all = 1e-3, sign = 0, size = 0;
                    [loop] for (uint round = 0; round < TRIES; round++)
                    {
                        float3 A = 0, B = 0, y = 0;
                        float ahead = 0, away = 0, far = 0;
                        votes = 0;
                        all = 1e-3;
                        [loop] for (uint k = 0; k < SAMPLES; k++)
                        {
                            float2 p, f, z;
                            float3 W;
                            if (!readCell(min(uint((k + 0.5) / SAMPLES * total), total - 1), p, f, W, z)) continue;
                            float moving = saturate(spread(f, W) * 2 - 0.5);
                            if (moving <= 0) continue;
                            float2 u = ray(p), e = t.xy - u * t.z, g = f / view;
                            float slope = max(spread(e, W), 1e-6);
                            float2 across = float2(-e.y, e.x) * sqrt(max(W.x * W.z - W.y * W.y, 0) / slope);
                            float3 b = float3(
                                dot(across, float2(-u.x * u.y, -1 - u.y * u.y)),
                                dot(across, float2(1 + u.x * u.x, u.x * u.y)),
                                dot(across, float2(-u.y, u.x))
                            );
                            float value = dot(across, g), miss = (value - dot(b, w)) * view;
                            float weight = moving / (1 + miss * miss / limit);
                            if (round == TRIES - 1)
                            {
                                float2 left = g - float2(w.y * (1 + u.x * u.x) - w.x * u.x * u.y - w.z * u.y, w.y * u.x * u.y - w.x * (1 + u.y * u.y) + w.z * u.x);
                                float near = dot(applied(W, e), left) / slope, sure = weight * slope;
                                ahead += near > 0 ? sure * near : 0;
                                away += near < 0 ? -sure * near : 0;
                                far += sure;
                            }
                            votes += weight * sqrt(max(W.x * W.z - W.y * W.y, 0));
                            all += moving * sqrt(max(W.x * W.z - W.y * W.y, 0));
                            weight *= weight;
                            A += weight * b.x * b;
                            B += weight * float3(b.y * b.yz, b.z * b.z);
                            y += weight * value * b;
                        }
                        if (round == TRIES - 1)
                        {
                            sign = ahead > away ? 1 : -1;
                            size = max(ahead, away) / max(far, 1e-6);
                            votes *= max(ahead, away) / max(ahead + away, 1e-9);
                            break;
                        }
                        A += (hold.x - hold.y) * course.x * course + float3(hold.y, 0, 0);
                        B += (hold.x - hold.y) * float3(course.y * course.yz, course.z * course.z) + float3(hold.y, 0, hold.y);
                        float keep = 1e-3 * (A.x + B.x) + 1e-6;
                        A.x += keep * 0.01;
                        B.x += keep * 0.01;
                        B.z += keep;
                        float c0 = B.x * B.z - B.y * B.y, c1 = A.z * B.y - A.y * B.z, c2 = A.y * B.y - A.z * B.x;
                        float inverse = 1 / max(A.x * c0 + A.y * c1 + A.z * c2, 1e-20);
                        y += hold.y * due + (hold.x - hold.y) * dot(course, due) * course;
                        w = inverse * float3(
                            dot(float3(c0, c1, c2), y),
                            dot(float3(c1, A.x * B.z - A.z * A.z, A.y * A.z - A.x * B.y), y),
                            dot(float3(c2, A.y * A.z - A.x * B.y, A.x * B.x - A.y * A.y), y)
                        );
                        limit = max(limit * 0.25, 0.8);
                    }
                    InterlockedMax(topVote, (uint(saturate(votes / all) * 4194303) << 8) | thread);
                    GroupMemoryBarrierWithGroupSync();
                    if ((topVote & 255) == thread)
                    {
                        turn = float4(w, 0);
                        step = t * sign * size;
                    }
                    GroupMemoryBarrierWithGroupSync();
                }

                [numthreads(THREADS, 1, 1)]
                void CSSearch(uint thread : SV_GroupIndex, uint3 group : SV_GroupID)
                {
                    uint total = uint(grid.x) * uint(grid.y);
                    fresh = true;
                    if (thread == 0) topVote = 0;
                    GroupMemoryBarrierWithGroupSync();
                    if (group.x == 0) firm = sure();
                    [branch] if (group.x == 0 && guess.w <= 0) searchTurn(thread, total);
                    else searchStep(thread, total);
                    if (thread == 0)
                    {
                        fitOut[uint2(0, group.x)] = turn;
                        fitOut[uint2(1, group.x)] = float4(step, 0);
                    }
                }

                Texture2D<float4> seeds : register(t5);

                [numthreads(THREADS, 1, 1)]
                void CSFit(uint thread : SV_GroupIndex, uint3 group : SV_GroupID)
                {
                    uint total = uint(grid.x) * uint(grid.y), kind = group.x + uint(args.y);
                    bool probe = kind >= 4;
                    fresh = probe || kind == 3 || kind == 2 && guess.w > 0;
                    if (kind == 2) firm = sure();
                    even = probe;
                    if (probe)
                    {
                        float share = pow(args.z, int(kind) - 5);
                        view *= share;
                        due.xy /= share;
                        slid.xy /= share;
                        centre.xy *= share;
                    }
                    if (thread == 0)
                    {
                        turn = kind == 0 || probe ? before[uint2(0, 0)] : kind == 1 ? float4(due, 0) : seeds[uint2(0, kind - 2)];
                        step = kind == 0 || probe ? before[uint2(1, 0)].xyz : kind == 1 ? slid + cross(centre, due) : seeds[uint2(1, kind - 2)].xyz;
                        raised = 0;
                        turn.xy *= lens.x / view;
                        step.xy *= lens.x / view;
                    }
                    GroupMemoryBarrierWithGroupSync();

                    float reach = 8;
                    [loop] for (int round = 0; round < ROUNDS; round++)
                    {
                        aim(turn.xyz);
                        Equations e = (Equations)0;
                        uint every = round < ROUNDS - 3 ? 3 : 1;
                        float sway = view * view * dot(turn.xyz, turn.xyz);
                        [loop] for (uint n = thread * every + uint(round) % every; n < total; n += THREADS * every)
                        {
                            float2 p, f, z;
                            float3 W;
                            if (!readCell(n, p, f, W, z)) continue;
                            float noise = min(0.01 + 0.35 * max(dot(f, f), sway), NOISE) + 0.0005 * dot(f, f), hold = LOOSE + z.y, cost = 0, smooth = probe ? SMOOTHER : SMOOTH;
                            float2 J[COLUMNS];
                            z.x = max(z.x + raised, 0);
                            float2 r = p + f - columns(p, turn.w, step, z.x, J), along = J[7];
                            float2 pull = applied(W, along);
                            float loose = hold * noise + spread(along, W);
                            if (z.x + dot(pull, r) / loose < 0)
                            {
                                cost = z.x * z.x * hold;
                                r += along * z.x;
                                z.x = 0;
                                J[7] = 0;
                                pull = 0;
                            }
                            float3 V = W - float3(pull.x * pull.x, pull.x * pull.y, pull.y * pull.y) / loose;
                            cost = 0.5 * (cost + spread(r, V) / noise + smooth * log(loose / (hold * noise)));
                            float world = exp(-cost / reach), still = exp(-(0.5 * spread(f, W) / noise + 0.2) / reach), lost = exp(-6 / reach);
                            float w = world / (world + still + lost), size = W.x + W.z;
                            float2 L = float2(sqrt(max(V.x, 1e-9)), 0);
                            L.y = V.y / L.x;
                            float M = sqrt(max(V.z - L.y * L.y, 0));
                            float a[COLUMNS], b[COLUMNS];
                            [unroll] for (int i = 0; i < COLUMNS; i++)
                            {
                                float2 j = i >= 4 && i < 7 ? J[i] * z.x : J[i];
                                a[i] = dot(L, j);
                                b[i] = M * j.y;
                            }
                            add(e, a, dot(L, r), w);
                            add(e, b, M * r.y, w);
                            float2 slope = applied(W, along), lean = applied(W, J[6]);
                            float g = J[4].x, k = w * smooth * noise / loose;
                            e.part[6].zw += k * g * g * W.xy;
                            e.part[7].xzw += k * g * float3(lean.x, g * W.z, lean.y);
                            e.part[8].y += k * dot(lean, J[6]);
                            e.part[10].xyz -= k * float3(g * slope, dot(slope, J[6]));
                            float sure = min(z.y, 4) * w;
                            e.part[STATS] += float4(-log(max(world, still) + lost) * reach * size, size, sure * log(max(z.x, 0.02)), sure);
                        }
                        gather(thread, e);
                        if (thread == 0)
                        {
                            float3 doubt;
                            float4 dm;
                            float3 dt;
                            float dl;
                            Equations whole = gathered();
                            solve(whole, turn, step, raised, probe ? FREE : 1, !fresh, last.z, kind == 1 && guess.w > 0 && before[uint2(3, 0)].w >= PROVEN, dm, dt, dl, doubt);
                            if (round < ROUNDS - 1 && dot(dm.xyz, dm.xyz) + dot(dt, dt) < 1)
                            {
                                turn += dm;
                                step += dt;
                                raised += dl;
                            }
                            float4 c2 = whole.part[STATS];
                            state = float2(c2.x / max(c2.y, 1e-3), exp(c2.z / max(c2.w, 1)));
                        }
                        GroupMemoryBarrierWithGroupSync();
                        reach = max(1, reach * 0.7);
                    }
                    if (thread == 0)
                    {
                        float3 gap = due - turn.xyz, course = dot(due, due) > 1e-10 ? normalize(due) : 0;
                        float3 off = slid + cross(centre, turn.xyz) - step;
                        float strange = last.x * dot(gap, gap) + (guess.w - last.x) * dot(course, gap) * dot(course, gap) + (fresh ? 0 : drift.w * dot(off, off));
                        state.x += probe ? 0 : min(strange * 0.001, 0.1);
                        fitOut[uint2(0, kind)] = turn;
                        fitOut[uint2(1, kind)] = float4(step, fresh);
                        fitOut[uint2(2, kind)] = float4(state, before[uint2(4, 0)].w == 1 ? before[uint2(0, 0)].w : 0, 0);
                        fitOut[uint2(3, kind)] = before[uint2(3, 0)].w;
                        fitOut[uint2(4, kind)] = float4(raised, 0, before[uint2(4, 0)].y, kind);
                    }
                }

                Texture2D<float4> choices : register(t0);

                [numthreads(1, 1, 1)]
                void CSPick()
                {
                    uint best = 0;
                    float low = 1e9;
                    float zoom = choices[uint2(0, 1)].w, gone = choices[uint2(2, 1)].z, fair = choices[uint2(2, 1)].x;
                    bool zoomed = choices[uint2(3, 1)].w >= PROVEN && abs(zoom) > 0.005 && fair + (abs(gone) > 0.005 && zoom * gone > 0 ? max(0.02, 0.04 * fair) : max(0.1, 0.1 * fair)) < choices[uint2(2, 0)].x;
                    [loop] for (uint i = 0; i < uint(args.x); i++)
                    {
                        float cost = choices[uint2(2, i)].x + (i == 1 ? (zoomed || abs(zoom) < 0.002 ? 0.01 : 0.1) : zoomed ? 1 : i == 0 ? 0 : i == 2 ? 0.01 : 0.05);
                        if (!(cost < low)) continue;
                        low = cost;
                        best = i;
                    }
                    float4 m = choices[uint2(0, best)], lift = choices[uint2(4, best)];
                    if (best == 1 && !zoomed) m.w = lift.w = 0;
                    fitOut[uint2(0, 0)] = m;
                    [unroll] for (uint k = 1; k < 3; k++) fitOut[uint2(k, 0)] = choices[uint2(k, best)];
                    fitOut[uint2(3, 0)] = choices[uint2(1, best)].w > 0 && choices[uint2(2, best)].x > GARBAGE ? 0 : choices[uint2(3, best)].w + 1;
                    fitOut[uint2(4, 0)] = lift;
                }

                Texture2D<float> currLuma : register(t0);
                Texture2D<float> prevLuma : register(t1);
                Texture2D<float4> fitIn : register(t2);
                Texture2D<float> frozenCells : register(t3);
                Texture2D<float2> nearCells : register(t4);
                Texture2D<float4> tilesIn : register(t0);
                RWTexture2D<float4> tilesOut : register(u0);

                [numthreads(8, 8, 1)]
                void CSAlign(uint3 group : SV_GroupID, uint3 id : SV_DispatchThreadID, uint thread : SV_GroupIndex)
                {
                    float4 m = fitIn[uint2(0, 0)];
                    float4 t = fitIn[uint2(1, 0)];
                    float2 p = id.xy + 0.5;
                    float2 z = nearCells.SampleLevel(lin, cellUv(p), 0);
                    z.x = max((z.x + 0.01) / (z.y + 0.01) + fitIn[uint2(4, 0)].y, 0);
                    float2 J[COLUMNS];
                    aim(m.xyz);
                    float2 q = columns(p, m.w, t.xyz, z.x, J);
                    Equations e = (Equations)0;
                    float2 edge = min(min(p, work.xy - p), min(q, work.xy - q));
                    if (min(edge.x, edge.y) > 2)
                    {
                        float2 s = level.zw;
                        float now = currLuma[id.xy];
                        float before = prevLuma.SampleLevel(lin, q * s, 0);
                        float2 g = 0.25 * float2(
                            prevLuma.SampleLevel(lin, (q + float2(1, 0)) * s, 0) - prevLuma.SampleLevel(lin, (q - float2(1, 0)) * s, 0)
                            + currLuma[id.xy + uint2(1, 0)] - currLuma[id.xy - uint2(1, 0)],
                            prevLuma.SampleLevel(lin, (q + float2(0, 1)) * s, 0) - prevLuma.SampleLevel(lin, (q - float2(0, 1)) * s, 0)
                            + currLuma[id.xy + uint2(0, 1)] - currLuma[id.xy - uint2(0, 1)]
                        );
                        float r = now - before, still = now - prevLuma[id.xy];
                        float slope = dot(g, g) + 0.00002;
                        float clean = args.x * args.x * slope + 0.0001, slide = dot(g, J[7]);
                        float wide = clean + slide * slide / (LOOSE + z.y);
                        float w = 1 / (1 + r * r / wide);
                        w *= w * clean / wide * saturate(1 - 2 * frozenCells.SampleLevel(lin, cellUv(p), 0));
                        float world = min(1, 2 * (still * still + GRAIN) / (still * still + r * r + GRAIN));
                        w *= world * world;
                        float a[COLUMNS];
                        [unroll] for (int i = 0; i < COLUMNS; i++) a[i] = dot(g, i >= 4 && i < 7 ? J[i] * z.x : J[i]);
                        add(e, a, r, w);
                        e.part[STATS].xy = float2(w * r * r, w);
                    }
                    [unroll] for (int k = 0; k < PARTS; k++) pool[thread * PARTS + k] = e.part[k];
                    GroupMemoryBarrierWithGroupSync();
                    if (thread < PARTS)
                    {
                        float4 sum = 0;
                        [loop] for (uint j = thread; j < 64 * PARTS; j += PARTS) sum += pool[j];
                        tilesOut[uint2(group.x * PARTS + thread, group.y)] = sum;
                    }
                }

                [numthreads(THREADS, 1, 1)]
                void CSSolve(uint thread : SV_GroupIndex)
                {
                    uint2 tiles = uint2(work.xy + 7.99) / 8;
                    uint total = tiles.x * tiles.y;
                    Equations e = (Equations)0;
                    [loop] for (uint n = thread; n < total; n += THREADS)
                    {
                        uint2 t = uint2(n % tiles.x, n / tiles.x);
                        [unroll] for (int k = 0; k < PARTS; k++) e.part[k] += tilesIn[uint2(t.x * PARTS + k, t.y)];
                    }
                    gather(thread, e);
                    if (thread == 0)
                    {
                        float4 m = fitIn[uint2(0, 0)], dm;
                        float4 t = fitIn[uint2(1, 0)], lift = fitIn[uint2(4, 0)];
                        float3 dt;
                        float dl;
                        Equations s = gathered();
                        float3 doubt;
                        float noise = s.part[STATS].x / max(s.part[STATS].y, 1) + 1e-6;
                        solve(s, m, t.xyz, lift.y, noise / NOISE, t.w == 0, 0, lift.w == 1, dm, dt, dl, doubt);
                        bool sound = dot(dm.xyz, dm.xyz) + dot(dt, dt) < 0.01;
                        fitOut[uint2(0, 0)] = sound ? m + dm : m;
                        fitOut[uint2(1, 0)] = sound ? float4(t.xyz + dt, t.w) : t;
                        fitOut[uint2(2, 0)] = fitIn[uint2(2, 0)];
                        fitOut[uint2(3, 0)] = float4(doubt * noise, fitIn[uint2(3, 0)].w);
                        fitOut[uint2(4, 0)] = lift + float4(0, sound ? dl : 0, 0, 0);
                    }
                }
                """;

        public const string Layers =
            Common
            + """
                float fairness(float cost)
                {
                    return saturate(2.5 - 1.5 * cost);
                }

                Texture2D<float4> flowIn : register(t0);
                Texture2D<float4> tensorIn : register(t1);
                Texture2D<float4> fitIn : register(t2);
                Texture2D<float2> depthBefore : register(t3);
                Texture2D<float> frozenIn : register(t4);
                RWTexture2D<float2> depthOut : register(u0);

                [numthreads(8, 8, 1)]
                void CSDepth(uint3 id : SV_DispatchThreadID)
                {
                    float4 m = fitIn[uint2(0, 0)], state = fitIn[uint2(2, 0)];
                    float4 t = fitIn[uint2(1, 0)], lift = fitIn[uint2(4, 0)];
                    float2 p = (id.xy + 0.5) * 4;
                    float4 flow = flowIn[id.xy];
                    float2 gone = p + flow.xy;
                    float3 grain = tensorIn[id.xy].xyz;
                    float moved = spread(flow.xy, grain), fair = fairness(state.x);
                    float open = parted(frozenIn[id.xy] * 6, moved) * parted((spread(placed(p, m, 0, 0) - p, grain) - 0.2) / 0.8, moved);
                    float2 old = depthBefore.SampleLevel(lin, cellUv(gone), 0);
                    if (t.w > 0 || any(gone < 0) || any(gone > work.xy)) old = 0;
                    float held = min(old.y, 400) * 0.95 * open;
                    float near = old.y > 1e-3 ? max(old.x / old.y + lift.x + lift.z, 0) : 1;
                    float3 r = rotated(float3(ray(p), 1), m.xyz);
                    near = clamp(near * r.z / max(1 - near * t.z, 0.3), 0, 8);
                    float3 s = r + near * t.xyz;
                    float iz = 1 / max(s.z, 0.05), f = view * (1 + m.w);
                    float2 u = s.xy * iz, along = f * iz * (t.xy - u * t.z);
                    float2 miss = gone - (work.xy * 0.5 + f * u);
                    float3 W = tensorIn[id.xy].xyz * saturate(1.25 - flow.z * 12) * open;
                    float2 pull = applied(W, along);
                    float strength = spread(along, W), noise = 0.06 + 0.001 * dot(flow.xy, flow.xy);
                    float change = dot(pull, miss) / max(strength, 1e-6);
                    float info = fair * strength / noise / (1 + spread(miss - along * change, W) / noise);
                    float jump = change * change * held * info / max(held + info, 1e-6);
                    held /= 1 + max(jump - 4, 0) * 0.25;
                    float both = held + info;
                    near = clamp(near + (change * info - 0.1) / max(both, 1), 0, 8) * pow(clamp(state.y, 0.2, 5), -0.02);
                    depthOut[id.xy] = float2(near * both, both);
                }

                Texture2D<float2> depthIn : register(t0);
                Texture2D<float> lumaIn : register(t1);
                Texture2D<float4> fitSolved : register(t2);
                RWTexture2D<float2> spreadOut : register(u0);

                [numthreads(8, 8, 1)]
                void CSSpread(uint3 id : SV_DispatchThreadID)
                {
                    float2 sum = float2(0.01, 0.01);
                    float centre = lumaIn.SampleLevel(lin, (id.xy + 0.5) * grid.zw, 0);
                    [loop] for (int ring = 0; ring < 6; ring++)
                    {
                        int step = ring == 0 ? 0 : 1 << (ring - 1);
                        [loop] for (int k = 0; k < (ring == 0 ? 1 : 8); k++)
                        {
                            static const int2 around[8] = { int2(1, 0), int2(1, 1), int2(0, 1), int2(-1, 1), int2(-1, 0), int2(-1, -1), int2(0, -1), int2(1, -1) };
                            int2 q = int2(id.xy) + around[k] * step;
                            if (any(q < 0) || any(q >= int2(grid.xy))) continue;
                            float2 d = depthIn[q];
                            float w = min(1, 60 / max(d.y, 1e-3)) * exp(-12 * abs(lumaIn.SampleLevel(lin, (q + 0.5) * grid.zw, 0) - centre)) / (1 + step * step * 3);
                            sum += w * d;
                        }
                    }
                    spreadOut[id.xy] = float2(max(sum.x / sum.y + fitSolved[uint2(4, 0)].y, 0), sum.y);
                }

                #define FLOOR 0.004
                #define AGING 0.006
                #define ALIKE 200
                #define OWN 0.002
                #define FLAT 0.0005
                #define FIRST 0.005

                float coverage(float4 trace)
                {
                    float through = trace.z / (trace.w + 1e-6), loose = max(trace.x - through * trace.z * trace.w / (trace.w + FLOOR) * (1 - smoothstep(0.5, 0.8, through)), 0);
                    return smoothstep(0.55, 0.8, trace.y / (loose + trace.y + FLOOR));
                }

                float clearness(float4 trace)
                {
                    return lerp(1, saturate((trace.z / (trace.w + FLOOR) - 0.12) * 1.2), coverage(trace));
                }

                Texture2D<float4> currColor : register(t0);
                Texture2D<float4> prevColor : register(t1);
                Texture2D<float4> plateIn : register(t2);
                Texture2D<float4> traceIn : register(t3);
                Texture2D<float4> fitNow : register(t4);
                Texture2D<float2> nearCells : register(t5);
                RWTexture2D<float4> plateOut : register(u0);
                RWTexture2D<float4> traceOut : register(u1);

                float4 smooth(Texture2D<float4> image, float2 at, float2 size)
                {
                    float2 c = floor(at - 0.5) + 0.5, f = at - c;
                    float2 w0 = f * (-0.5 + f * (1 - 0.5 * f)), w1 = 1 + f * f * (-2.5 + 1.5 * f);
                    float2 w2 = f * (0.5 + f * (2 - 1.5 * f)), w3 = f * f * (-0.5 + 0.5 * f);
                    float2 w12 = w1 + w2, t12 = (c + w2 / w12) / size, t0 = (c - 1) / size, t3 = (c + 2) / size;
                    float4 r = image.SampleLevel(lin, t12, 0) * w12.x * w12.y;
                    r += image.SampleLevel(lin, float2(t0.x, t12.y), 0) * w0.x * w12.y;
                    r += image.SampleLevel(lin, float2(t3.x, t12.y), 0) * w3.x * w12.y;
                    r += image.SampleLevel(lin, float2(t12.x, t0.y), 0) * w12.x * w0.y;
                    r += image.SampleLevel(lin, float2(t12.x, t3.y), 0) * w12.x * w3.y;
                    return saturate(r / (w12.x * w12.y + (w0.x + w3.x) * w12.y + w12.x * (w0.y + w3.y)));
                }

                float3 slopes(Texture2D<float4> image, int2 at)
                {
                    int2 most = int2(full.xy) - 1;
                    float3 light = float3(0.3, 0.55, 0.15);
                    float x = dot(image[min(at + int2(1, 0), most)].rgb - image[max(at - int2(1, 0), 0)].rgb, light);
                    float y = dot(image[min(at + int2(0, 1), most)].rgb - image[max(at - int2(0, 1), 0)].rgb, light);
                    return float3(x, y, sqrt(x * x + y * y));
                }

                float entered(float2 from, float2 to)
                {
                    float border = 0;
                    int2 most = int2(full.xy) - 1;
                    [unroll] for (int k = 1; k <= 10; k++)
                    {
                        float4 there = traceIn[clamp(int2(lerp(to, from, k * 0.11)), 0, most)];
                        border = max(border, max(coverage(there), saturate(there.y / FIRST - 0.5)));
                    }
                    float2 low = 1, high = 0, mean = 0;
                    [unroll] for (int n = 0; n < 8; n++)
                    {
                        static const int2 around[8] = { int2(2, 1), int2(-1, 2), int2(-2, -1), int2(1, -2), int2(4, -1), int2(1, 4), int2(-4, 1), int2(-1, -4) };
                        float2 light = float2(dot(currColor[clamp(int2(to) + around[n], 0, most)].rgb, 1.0 / 3), dot(plateIn.SampleLevel(lin, (from + plate.zw + around[n]) / plate.xy, 0).rgb, 1.0 / 3));
                        low = min(low, light);
                        high = max(high, light);
                        mean += light / 8;
                    }
                    float2 contrast = high - low;
                    return border * (1 - saturate((contrast.x * 0.9 - contrast.y) * 40) * saturate((mean.x - mean.y) * 20 - 0.5));
                }

                [numthreads(8, 8, 1)]
                void CSLayers(uint3 id : SV_DispatchThreadID)
                {
                    int2 guard = int2(plate.zw), at = int2(id.xy) - guard, most = int2(full.xy) - 1;
                    float2 p = at + 0.5;
                    float near = nearCells.SampleLevel(lin, cellUvFull(clamp(p, 0, full.xy)), 0).x;
                    float2 q = placedFull(p, fitNow[uint2(0, 0)], fitNow[uint2(1, 0)].xyz, near), size = plate.xy;
                    bool seen = all(q + guard > 0) && all(q + guard < size);
                    float4 old = seen ? smooth(plateIn, q + guard, size) : 0;
                    float proof = seen ? plateIn[int2(q + guard)].a : 0;
                    if (any(at < 0) || any(at > most))
                    {
                        float3 t = fitNow[uint2(1, 0)].xyz;
                        float slide = length(t.xy * lens.y - (p - full.xy * 0.5) * t.z);
                        plateOut[id.xy] = float4(old.rgb, max(proof - 0.002 - min(slide * AGING, 0.1), 0));
                        return;
                    }
                    float3 now = currColor[at].rgb, then = prevColor[at].rgb;
                    float4 trace = traceIn[at], was = plateIn[id.xy];
                    float fair = fairness(fitNow[uint2(2, 0)].x), weight = saturate((length(q - p) - 0.5) * 0.5) * fair;
                    if (fair <= 0)
                    {
                        traceOut[at] = trace;
                        plateOut[id.xy] = float4(now, clearness(trace) < 0.9 ? 0.3 : 0.5);
                        return;
                    }
                    float3 seenChange = now - then, dueChange = old.rgb - was.rgb, darkest = old.rgb, brightest = old.rgb;
                    float2 move = p - q;
                    float loosely = 1 + min(length(move) * 0.02, 3);
                    [unroll] for (int n = 0; n < 8; n++)
                    {
                        static const float2 beyond[4] = { float2(1, 0), float2(0, 1), float2(-1, 0), float2(0, -1) };
                        float4 next = plateIn.SampleLevel(lin, (q + guard + beyond[n & 3] * (n < 4 ? 1 : loosely)) / size, 0);
                        if (next.a < 0.45) continue;
                        darkest = min(darkest, next.rgb);
                        brightest = max(brightest, next.rgb);
                    }
                    float3 wrong = now - clamp(now, darkest, brightest);
                    float still = dot(seenChange, seenChange), due = dot(dueChange, dueChange), world = dot(wrong, wrong);
                    bool keep = false;
                    if (weight > 0)
                    {
                        float held = 0, loose = 0, around = 0, between = 0;
                        if (still < FLAT)
                        {
                            float holds[12];
                            [unroll] for (int k = 0; k < 12; k++)
                            {
                                static const int2 reach[12] = {
                                    int2(6, 1), int2(-1, 6), int2(-6, -1), int2(1, -6),
                                    int2(13, 13), int2(-13, 13), int2(-13, -13), int2(13, -13),
                                    int2(52, 9), int2(-9, 52), int2(-52, -9), int2(9, -52)
                                };
                                int2 next = clamp(at + int2(reach[k] * 0.25 / lens.z), 0, most);
                                float3 apart = currColor[next].rgb - now;
                                float4 there = traceIn[next];
                                float same = dot(apart, apart) < FLAT, over = coverage(there), sum = there.x + there.y;
                                holds[k] = same * over;
                                held += holds[k];
                                around += over;
                                loose += same * (1 - over) * sum / (sum + FLOOR);
                            }
                            [unroll] for (int g = 0; g < 12; g += 4) between += holds[g] * holds[g + 2] + holds[g + 1] * holds[g + 3];
                        }
                        float3 a = slopes(currColor, at), b = slopes(prevColor, at);
                        float shape = saturate(min(a.z, b.z) * 12 - 0.2) * saturate(dot(a.xy, b.xy) / max(a.z * b.z, 1e-6) * 5 - 4);
                        float beside = max(around - 1, 0) * 0.4;
                        [unroll] for (int j = 0; j < 8; j++)
                        {
                            static const int2 close[8] = { int2(2, 1), int2(-1, 2), int2(-2, -1), int2(1, -2), int2(5, -3), int2(3, 5), int2(-5, 3), int2(-3, -5) };
                            int2 next = clamp(at + close[j], 0, most);
                            float3 apart = currColor[next].rgb - now;
                            beside += (1 - clearness(traceIn[next])) / (1 + dot(apart, apart) * ALIKE);
                        }
                        float sure = weight * saturate(proof * 5 - 3), inner = sure > 0 && world > 0.0012 ? entered(q, p) : 0, ease = 1 / (1 + (still + due) * 10);
                        float across = abs(dot(a.xy, move)), slant = smoothstep(0.25, 0.5, across / max(a.z * length(move), 1e-6));
                        float passing = 3 * slant * min(across * across * 0.25, a.z * a.z);
                        float stays = shape * saturate(1 - still * 4 / max(passing, 1e-6)) * min(passing, 0.06);
                        trace *= exp(-sure / 16);
                        if (proof > 0.45 && world < 0.0012) trace.y *= 1 - 0.25 * weight;
                        trace.y += min(max(sure * saturate(shape * slant + beside * 0.4 + inner) * min(world, 0.06), weight * stays), trace.y * 3 + FIRST);
                        trace.xzw += sure * ease * float3(still, dot(seenChange, dueChange), due);
                        keep = proof > 0.6 && world > 0.004 && still < world * 0.2 && shape * slant + beside + inner > 0.3;
                        int2 from = int2(q);
                        if (still > 0.004 && all(from >= 0) && all(from <= most) && clearness(traceIn[from]) > 0.9)
                        {
                            float3 direct = now - prevColor.SampleLevel(lin, q * full.zw, 0).rgb;
                            if (dot(direct, direct) < still * 0.15) trace.y *= 1 - 0.95 * weight;
                        }
                        if (still < FLAT)
                        {
                            if (held > loose && (proof < 0.45 || world > 0.0012 || between > 1.5)) trace.y = max(trace.y, min(trace.y + 0.008 * weight, 0.06));
                            else if (loose > held * 6) trace.y *= 1 - 0.2 * weight;
                        }
                    }
                    traceOut[at] = trace;
                    float4 fresh = float4(now, weight <= 0 ? max(was.a, 0.5) : world < 0.003 + still * 0.1 ? min(max(proof, 0.5) + 0.1, 1) : 0.5);
                    bool covered = clearness(trace) < 0.9;
                    float hidden = !covered ? proof - 0.05 : world < OWN && weight > 0 ? proof * 0.7 : proof - 0.002;
                    plateOut[id.xy] = !covered && !keep ? fresh : proof > 0.45 ? float4(old.rgb, hidden) : float4(now, 0.3);
                }

                Texture2D<float4> traceNow : register(t0);
                RWTexture2D<float> frozenOut : register(u0);

                [numthreads(8, 8, 1)]
                void CSFrozen(uint3 id : SV_DispatchThreadID)
                {
                    float sum = 0;
                    [unroll] for (int k = 0; k < 16; k++)
                        sum += clearness(traceNow[int2((id.xy + (float2(k & 3, k >> 2) + 0.5) * 0.25) * 4 / lens.z)]) < 0.5 ? 1 : 0;
                    frozenOut[id.xy] = sum / 16;
                }

                Texture2D<float2> nearIn : register(t0);
                Texture2D<float> frozenCells : register(t1);
                RWTexture2D<float4> rowsOut : register(u0);

                [numthreads(1, 8, 1)]
                void CSRows(uint3 id : SV_DispatchThreadID)
                {
                    float4 sums = 0;
                    float cross = 0;
                    [loop] for (uint x = 0; x < (uint)grid.x; x++)
                    {
                        float2 near = nearIn[uint2(x, id.y)];
                        float weight = near.y / (near.y + 20) * (1 - frozenCells[uint2(x, id.y)]), across = (x + 0.5) * grid.z - 0.5;
                        sums += weight * float4(1, across, across * across, near.x);
                        cross += weight * across * near.x;
                    }
                    rowsOut[uint2(0, id.y)] = sums;
                    rowsOut[uint2(1, id.y)] = cross;
                }

                float4 VSMain(uint id : SV_VertexID) : SV_Position
                {
                    float2 uv = float2((id << 1) & 2, id & 2);
                    return float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
                }

                Texture2D<float4> captured : register(t0);

                float4 PSShrink(float4 pos : SV_Position) : SV_Target
                {
                    float2 size;
                    captured.GetDimensions(size.x, size.y);
                    int2 taps = max((int2)ceil(args.xy * 0.5 - 0.01), 1);
                    float2 low = (pos.xy - 0.5) * args.xy + args.zw, step = args.xy / taps;
                    float4 sum = 0;
                    [loop] for (int k = 0; k < taps.x * taps.y; k++)
                        sum += captured.SampleLevel(lin, (low + (float2(k % taps.x, k / taps.x) + 0.5) * step) / size, 0);
                    return sum / (taps.x * taps.y);
                }

                Texture2D<float4> frame : register(t0);
                Texture2D<float4> plateNow : register(t1);
                Texture2D<float4> traceMap : register(t2);

                float4 PSBackdrop(float4 pos : SV_Position) : SV_Target
                {
                    float4 seen = plateNow[int2(pos.xy)];
                    float known = smoothstep(0.4, 0.5, seen.a);
                    return float4(seen.rgb * known, known);
                }

                struct Masks
                {
                    float4 world : SV_Target0;
                    float4 front : SV_Target1;
                };

                Masks PSMasks(float4 pos : SV_Position)
                {
                    int2 at = int2(pos.xy) - 1, most = int2(full.xy) - 1;
                    float front = 0;
                    [loop] for (int k = 0; k < 9; k++)
                    {
                        int2 p = clamp(at + int2(k % 3, k / 3), 0, most);
                        float3 off = abs(frame[p].rgb - plateNow[p + int2(plate.zw)].rgb);
                        float4 trace = traceMap[p];
                        front = max(front, smoothstep(0.02, 0.07, max(off.x, max(off.y, off.z))) * smoothstep(FIRST, FIRST * 2, trace.y));
                        front = max(front, smoothstep(0.1, 0.4, 1 - clearness(trace)));
                    }
                    Masks masks;
                    masks.world = 1 - front;
                    masks.front = front;
                    return masks;
                }
                """;
    }
}
