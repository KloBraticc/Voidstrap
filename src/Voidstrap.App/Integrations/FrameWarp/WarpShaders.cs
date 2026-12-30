namespace Voidstrap.Integrations.FrameWarp
{
    internal static class WarpShaders
    {
        public const string Common = """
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
                float4 orbit;
                float4 drift;
                float4 beyond;
                float4 widening;
            };

            #define CUT 3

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

            float lasting(float cost)
            {
                return cost > CUT ? 0 : 1;
            }

            float fairness(float cost)
            {
                return saturate(2.5 - 1.5 * cost);
            }

            float4 sound(float4 v)
            {
                return all(isfinite(v)) ? v : 0;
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

            #define VAGUE 0.1

            SamplerState lin : register(s0);
            Texture2D<float4> known : register(t0);
            Texture2D<float4> coarse : register(t1);
            RWTexture2D<float4> image : register(u0);

            [numthreads(8, 8, 1)]
            void CSGather(uint3 id : SV_DispatchThreadID)
            {
                int2 low = int2(floor(id.xy * args.xy));
                float4 sum = 0;
                [loop] for (int k = 0; k < 16; k++)
                {
                    int2 p = low + int2(k & 3, k >> 2);
                    if (any(p >= int2(grid.xy))) continue;
                    float4 c = known[p];
                    sum += c * smoothstep(VAGUE, VAGUE * 2, c.a);
                }
                image[id.xy] = float4(sum.rgb / max(sum.a, 1e-3), saturate(sum.a / 8));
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
                float4 around = 0;
                [loop] for (int k = 0; k < 4; k++) around += coarse.SampleLevel(lin, uv + (float2(k & 1, k >> 1) - 0.5) * grid.zw, 0) * 0.25;
                float4 own = known[id.xy];
                image[id.xy] = float4(lerp(around.rgb, own.rgb, own.a), saturate(own.a + around.a * (1 - own.a)));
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
                #define PROBED 5
                #define ANEW 0.08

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

                bool widens(uint kind)
                {
                    return (kind == 1 || kind == PROBED - 1) && drift.w > 0;
                }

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
                    float stiff[8] = { 1e-6 * size, 1e-6 * size, 0.002 * size, 1e-5 * size + widening.y * units * (zooming ? 0.01 : 1), 1e-4 * size, 1e-4 * size, 1e-4 * size, carried ? last.y * units : 1e6 * size };
                    float now[8] = { m.x, m.y, m.z, m.w - widening.x, t.x, t.y, t.z, lift - (carried ? wanted : 0) };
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
                    if (carried || zooming)
                    {
                        float3 off = slid + cross(centre, m.xyz) - t;
                        float hold = drift.w * units * (zooming ? 0.25 : 1 / (1 + dot(off, off) * drift.w * 0.02));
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
                    float near = nearBefore.SampleLevel(lin, cellUv(placed(p, float4(due, widening.x), 0, 0)), 0).x;
                    flowOut[id.xy] = float4(placed(p, float4(due, widening.x), slid + cross(centre, due), near) - p, 0, 0);
                }

                Texture2D<float4> flowIn : register(t0);
                Texture2D<float4> tensorIn : register(t1);
                Texture2D<float> frozenIn : register(t2);
                Texture2D<float2> nearIn : register(t3);
                Texture2D<float4> before : register(t4);
                RWTexture2D<float4> fitOut : register(u0);

                static bool fresh, even;

                float4 prior(uint i)
                {
                    return sound(before[uint2(i, 0)]);
                }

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
                    if (k < 6) return prior(0);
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
                    bool probe = kind >= PROBED;
                    fresh = kind >= 3;
                    even = probe;
                    if (kind == 2) firm = sure();
                    if (probe) view *= exp(args.z * (int(kind) - PROBED - 2));
                    if (thread == 0)
                    {
                        uint seed = kind == 2 ? 0 : 1;
                        turn = kind == 0 ? prior(0) : kind == 1 || probe ? float4(due, 0) : seeds[uint2(0, seed)];
                        turn.w = probe ? prior(0).w : widening.x;
                        step = slid + cross(centre, turn.xyz);
                        if (kind == PROBED - 1) turn.w += clamp(step.z - seeds[uint2(1, seed)].z, -0.3, 0.3);
                        if (kind == 0) step = prior(1).xyz;
                        if (kind == 2 && guess.w <= 0 || kind == 3) step = seeds[uint2(1, seed)].xyz;
                        raised = 0;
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
                            solve(whole, turn, step, raised, 1, !fresh, last.z, widens(kind), dm, dt, dl, doubt);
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
                        float strange = last.x * dot(gap, gap) + (guess.w - last.x) * dot(course, gap) * dot(course, gap) + drift.w * dot(off, off);
                        strange += widening.y * (turn.w - widening.x) * (turn.w - widening.x) * (widens(kind) ? 0.01 : 1);
                        state.x += probe ? 0 : min(strange * 0.001, fresh ? 0.4 : 0.1);
                        fitOut[uint2(0, kind)] = turn;
                        fitOut[uint2(1, kind)] = float4(step, fresh);
                        fitOut[uint2(2, kind)] = float4(state, 0, 0);
                        fitOut[uint2(3, kind)] = 0;
                        fitOut[uint2(4, kind)] = float4(raised, 0, prior(4).y, kind);
                    }
                }

                Texture2D<float4> choices : register(t0);

                [numthreads(1, 1, 1)]
                void CSPick()
                {
                    uint best = 0;
                    float low = 1e9;
                    [loop] for (uint i = 0; i < uint(args.x); i++)
                    {
                        float cost = choices[uint2(2, i)].x, odd = 3 * abs(choices[uint2(0, i)].w - widening.x);
                        cost += i == 0 ? 0 : i == 1 ? min(0.01 + odd, 0.1) : i == 2 ? 0.01 : max(0.05, ANEW * cost) + (i > 3 ? min(odd, 0.05) : 0);
                        if (!(cost < low)) continue;
                        low = cost;
                        best = i;
                    }
                    fitOut[uint2(0, 0)] = sound(choices[uint2(0, best)]);
                    [unroll] for (uint k = 1; k < 3; k++) fitOut[uint2(k, 0)] = sound(choices[uint2(k, best)]);
                    fitOut[uint2(3, 0)] = 0;
                    fitOut[uint2(4, 0)] = sound(choices[uint2(4, best)]);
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
                        solve(s, m, t.xyz, lift.y, noise / NOISE, t.w == 0, 0, widens(uint(lift.w)), dm, dt, dl, doubt);
                        bool sound = dot(dm.xyz, dm.xyz) + dot(dt, dt) < 0.01;
                        fitOut[uint2(0, 0)] = sound ? m + dm : m;
                        fitOut[uint2(1, 0)] = sound ? float4(t.xyz + dt, t.w) : t;
                        fitOut[uint2(2, 0)] = fitIn[uint2(2, 0)];
                        fitOut[uint2(3, 0)] = float4(doubt * noise, 0);
                        fitOut[uint2(4, 0)] = lift + float4(0, sound ? dl : 0, 0, 0);
                    }
                }

                #define WIDE 9
                #define PACKS 14
                #define TELLERS 64
                #define CROWD 300
                #define UNSEEN 0.1
                #define ASTRAY 0.09
                #define APART 0.003

                groupshared float4 told[TELLERS * PACKS];

                void tell(uint thread, float4 mine[PACKS])
                {
                    [unroll] for (int k = 0; k < PACKS; k++) told[thread * PACKS + k] = mine[k];
                    GroupMemoryBarrierWithGroupSync();
                    float4 sum = 0;
                    if (thread < PACKS)
                    {
                        [loop] for (uint i = thread; i < TELLERS * PACKS; i += PACKS) sum += told[i];
                    }
                    GroupMemoryBarrierWithGroupSync();
                    if (thread < PACKS) told[thread] = sum;
                    GroupMemoryBarrierWithGroupSync();
                }

                [numthreads(8, 8, 1)]
                void CSCompare(uint3 group : SV_GroupID, uint3 id : SV_DispatchThreadID, uint thread : SV_GroupIndex)
                {
                    float4 m = fitIn[uint2(0, 0)], t = fitIn[uint2(1, 0)];
                    float2 p = id.xy + 0.5, z = nearCells.SampleLevel(lin, cellUv(p), 0);
                    z.x = max((z.x + 0.01) / (z.y + 0.01) + fitIn[uint2(4, 0)].y, 0);
                    float2 J[COLUMNS], a = ray(p);
                    aim(m.xyz);
                    float2 q = columns(p, m.w, t.xyz, z.x, J), edge = min(min(p, work.xy - p), min(q, work.xy - q));
                    float4 mine[PACKS];
                    [unroll] for (int c = 0; c < PACKS; c++) mine[c] = 0;
                    if (min(edge.x, edge.y) > 2)
                    {
                        float2 s = level.zw;
                        float now = currLuma[id.xy], before = prevLuma.SampleLevel(lin, q * s, 0);
                        float2 g = 0.25 * float2(
                            prevLuma.SampleLevel(lin, (q + float2(1, 0)) * s, 0) - prevLuma.SampleLevel(lin, (q - float2(1, 0)) * s, 0)
                            + currLuma[id.xy + uint2(1, 0)] - currLuma[id.xy - uint2(1, 0)],
                            prevLuma.SampleLevel(lin, (q + float2(0, 1)) * s, 0) - prevLuma.SampleLevel(lin, (q - float2(0, 1)) * s, 0)
                            + currLuma[id.xy + uint2(0, 1)] - currLuma[id.xy - uint2(0, 1)]
                        );
                        float miss = now - before, still = now - prevLuma[id.xy], slide = dot(g, J[7]);
                        float clean = args.x * args.x * (dot(g, g) + 0.00002) + 0.0001, wide = clean + slide * slide / APART, w = 1 / (1 + miss * miss / wide);
                        float world = min(1, 2 * (still * still + GRAIN) / (still * still + miss * miss + GRAIN));
                        w *= w * world * world * clean / wide * saturate(1 - 2 * frozenCells.SampleLevel(lin, cellUv(p), 0));
                        float scale = view * (1 + m.w), deep = max(dot(pose[2].xy, a) + ahead.z + z.x * t.z, 0.05);
                        float2 u = (q - work.xy * 0.5) / scale, broader = u - (float2(dot(pose[0].xy, a), dot(pose[1].xy, a)) - u * dot(pose[2].xy, a)) / deep;
                        float row[WIDE + 1];
                        [unroll] for (int i = 0; i < COLUMNS; i++) row[i] = dot(g, i >= 4 && i < 7 ? J[i] * z.x : J[i]);
                        row[COLUMNS] = scale * dot(g, broader);
                        row[WIDE] = miss;
                        int at = 0;
                        [unroll] for (int k = 0; k < WIDE; k++)
                            [unroll] for (int l = k; l <= WIDE; l++, at++) mine[at >> 2][at & 3] += w * row[k] * row[l];
                        mine[PACKS - 1].zw = float2(w * miss * miss, w);
                    }
                    tell(thread, mine);
                    if (thread < PACKS) tilesOut[uint2(group.x * PACKS + thread, group.y)] = told[thread];
                }

                void weigh()
                {
                    float4 m = fitIn[uint2(0, 0)], rest = told[PACKS - 1], M[WIDE * 4];
                    float3 t = fitIn[uint2(1, 0)].xyz;
                    float noise = rest.z / max(rest.w, 1) + 1e-6;
                    [unroll] for (int r = 0; r < WIDE; r++)
                    {
                        [unroll] for (int s = 0; s <= WIDE; s++)
                        {
                            int low = min(r, s), at = low * (19 - low) / 2 + max(r, s);
                            if (s < WIDE) M[r * 4 + (s >> 2)][s & 3] = told[at >> 2][at & 3] / noise;
                            else M[r * 4 + 2].y = told[at >> 2][at & 3] / noise;
                        }
                        M[r * 4 + 2].zw = float2(r == 0, r == 1);
                        M[r * 4 + 3] = float4(r == 3, r == COLUMNS, 0, 0);
                    }
                    float size = M[0].x + M[4].y + 1e-3, vague = CROWD * UNSEEN;
                    float stiff[WIDE] = { 1e-6 * size, 1e-6 * size, 0.002 * size, vague, 1e-4 * size, 1e-4 * size, 1e-4 * size, CROWD / ASTRAY, vague };
                    [unroll] for (int n = 0; n < WIDE; n++) M[n * 4 + (n >> 2)][n & 3] += stiff[n];
                    float3 off = slid + cross(centre, m.xyz) - t;
                    float hold = 0.25 * drift.w / NOISE / (widens(uint(fitIn[uint2(4, 0)].w)) ? 1 : 1 + dot(off, off) * drift.w * 0.02);
                    float3 C[3] = { hold * float3(0, -centre.z, centre.y), hold * float3(centre.z, 0, -centre.x), hold * float3(-centre.y, centre.x, 0) };
                    [unroll] for (int u = 0; u < 3; u++)
                    {
                        float3 across = float3(C[0][u], C[1][u], C[2][u]);
                        M[u * 4 + 2].y -= dot(across, off);
                        M[u * 4 + 1].xyz -= across;
                        M[u * 4].xyz += across.x * float3(0, -centre.z, centre.y) + across.y * float3(centre.z, 0, -centre.x) + across.z * float3(-centre.y, centre.x, 0);
                        M[u * 4 + 18].y += hold * off[u];
                        M[u * 4 + 17][u] += hold;
                        M[u * 4 + 16].xyz -= C[u];
                    }
                    float own[WIDE];
                    [unroll] for (int d = 0; d < WIDE; d++) own[d] = max(M[d * 4 + (d >> 2)][d & 3], 1e-6 * size);
                    [loop] for (uint i = 0; i < WIDE; i++)
                    {
                        uint part = i >> 2;
                        float4 pick = uint4(0, 1, 2, 3) == (i & 3);
                        float inv = 1 / max(dot(M[i * 4 + part], pick), 1e-6 * own[i]);
                        float4 a = M[i * 4] * inv, b = M[i * 4 + 1] * inv, c = M[i * 4 + 2] * inv, e = M[i * 4 + 3] * inv;
                        [loop] for (uint j = 0; j < WIDE; j++)
                        {
                            float f = j == i ? -1 : dot(M[j * 4 + part], pick), keep = j != i;
                            M[j * 4] = keep * M[j * 4] - f * a;
                            M[j * 4 + 1] = keep * M[j * 4 + 1] - f * b;
                            M[j * 4 + 2] = keep * M[j * 4 + 2] - f * c;
                            M[j * 4 + 3] = keep * M[j * 4 + 3] - f * e;
                        }
                    }
                    fitOut[uint2(0, 0)] = float4(m.xy + float2(M[2].y, M[6].y), log(1 + m.w) + M[14].y, M[34].y);
                    fitOut[uint2(1, 0)] = CROWD * float4(M[2].zw, M[3].xy);
                    fitOut[uint2(2, 0)] = CROWD * float4(M[6].w, M[7].xy, M[15].x);
                    fitOut[uint2(3, 0)] = float4(CROWD * float2(M[15].y, M[35].y), fitIn[uint2(2, 0)].x, fitIn[uint2(1, 0)].w);
                }

                [numthreads(TELLERS, 1, 1)]
                void CSWeigh(uint thread : SV_GroupIndex)
                {
                    uint2 tiles = uint2(work.xy + 7.99) / 8;
                    float4 mine[PACKS];
                    [unroll] for (int c = 0; c < PACKS; c++) mine[c] = 0;
                    [loop] for (uint n = thread; n < tiles.x * tiles.y; n += TELLERS)
                        [unroll] for (int k = 0; k < PACKS; k++) mine[k] += tilesIn[uint2(n % tiles.x * PACKS + k, n / tiles.x)];
                    tell(thread, mine);
                    if (thread == 0) weigh();
                }
                """;

        public const string Layers =
            Common
            + """
                Texture2D<float4> colour : register(t0);
                RWTexture2D<float4> lowOut : register(u0);
                RWTexture2D<float4> highOut : register(u1);

                [numthreads(8, 8, 1)]
                void CSRange(uint3 id : SV_DispatchThreadID)
                {
                    int2 most = int2(full.xy) - 1;
                    float3 low = 1, high = 0;
                    [unroll] for (int k = 0; k < 9; k++)
                    {
                        float3 c = colour[clamp(int2(id.xy) + int2(k % 3 - 1, k / 3 - 1), 0, most)].rgb;
                        low = min(low, c);
                        high = max(high, c);
                    }
                    float3 span = high - low;
                    lowOut[id.xy] = float4(low, 1);
                    highOut[id.xy] = float4(high, max(span.x, max(span.y, span.z)));
                }

                Texture2D<float4> plateIn : register(t0);
                Texture2D<float4> fillIn : register(t1);

                [numthreads(8, 8, 1)]
                void CSExpect(uint3 id : SV_DispatchThreadID)
                {
                    int2 most = int2(full.xy) - 1;
                    float3 low = 1, high = 0;
                    float sure = 1;
                    [unroll] for (int k = 0; k < 9; k++)
                    {
                        int2 n = clamp(int2(id.xy) + int2(k % 3 - 1, k / 3 - 1), 0, most);
                        float4 c = plateIn[n + int2(beyond.xy)];
                        float3 e = lerp(fillIn.SampleLevel(lin, (n + 0.5 + beyond.xy) * beyond.zw, 0).rgb, c.rgb / max(c.a, 0.01), smoothstep(0.1, 0.4, c.a));
                        low = min(low, e);
                        high = max(high, e);
                        sure = min(sure, c.a);
                    }
                    lowOut[id.xy] = float4(low, sure);
                    highOut[id.xy] = float4(high, 1);
                }

                #define KEPT 0.25
                #define ALIKE 120
                #define MOST 0.3
                #define TOLERANCE 0.012
                #define DOUBT 0.04
                #define GUESS 0.15
                #define LEARNING 0.5
                #define CAREFUL 0.35
                #define PATCH 9
                #define NUDGE 3
                #define PRIOR 0.05
                #define FORGET 0.03
                #define LOOSELY 0.3
                #define UNUSUAL 0.4
                #define LEAST 0.2
                #define SELDOM 0.03
                #define ASTRAY 0.3
                #define NEARBY 0.36
                #define JOINED 0.8
                #define BODY 0.15
                #define HAND 0.22

                Texture2D<float4> now : register(t0);
                Texture2D<float4> lowThen : register(t1);
                Texture2D<float4> highThen : register(t2);
                Texture2D<float4> votesThen : register(t3);
                Texture2D<float2> matteThen : register(t4);
                Texture2D<float2> nearCells : register(t5);
                Texture2D<float4> fitNow : register(t6);
                Texture2D<float4> lowPlate : register(t7);
                Texture2D<float4> highPlate : register(t8);
                Texture2D<float4> lowNow : register(t9);
                Texture2D<float4> highNow : register(t10);
                Texture2D<float> habit : register(t11);
                Texture2D<float2> panels : register(t12);
                Texture2D<float4> zoneBefore : register(t13);
                Texture2D<float4> flowSeen : register(t14);
                Texture2D<float4> paletteThen : register(t15);
                RWTexture2D<float4> votesOut : register(u0);

                float away(Texture2D<float4> low, Texture2D<float4> high, float3 c, float2 at, float tolerance)
                {
                    float2 uv = at * full.zw;
                    float3 off = max(max(low.SampleLevel(lin, uv, 0).rgb - c, c - high.SampleLevel(lin, uv, 0).rgb) - tolerance, 0);
                    return min(max(off.x, max(off.y, off.z)), MOST);
                }

                float apartFrom(float3 c, float2 at, float own)
                {
                    return away(lowNow, highNow, c, at, TOLERANCE) * saturate(1 - matteThen.SampleLevel(lin, at * full.zw, 0).y + own);
                }

                float bright(int2 p, int2 most)
                {
                    return dot(now[clamp(p, 0, most)].rgb, float3(0.3, 0.6, 0.1));
                }

                bool within(float2 p)
                {
                    return all(p > 2) && all(p < full.xy - 2);
                }

                #define TONES 16
                #define WARMTHS 32
                #define GREENS 16
                #define SHELVES 4
                #define TOTAL int2(WARMTHS - 1, GREENS - 1)

                int3 toned(float3 c)
                {
                    float grey = dot(c, float3(0.25, 0.5, 0.25));
                    return int3(saturate(float3(grey, 0.5 + 0.75 * (c.r - c.b), 0.5 + 0.5 * (2 * c.g - c.r - c.b))) * float3(TONES, WARMTHS, GREENS) - 0.001);
                }

                int2 shelved(int3 t)
                {
                    return int2(t.y + WARMTHS * (t.x % SHELVES), t.z + GREENS * (t.x / SHELVES));
                }

                float homely(float2 p, float joined)
                {
                    float away_ = length(p - full.xy * float2(0.5, 0.95));
                    if (length(orbit.xyz) >= 0.1) away_ = min(away_, length(p - full.xy * 0.5 - lens.y * orbit.xy / max(orbit.z, 0.05)));
                    float reach = lerp(NEARBY, JOINED, smoothstep(0.3, 0.9, joined));
                    return 1 - smoothstep(reach, reach * 1.4, away_ * full.w);
                }

                float central(float2 p)
                {
                    if (drift.w <= 0) return 0;
                    if (length(orbit.xyz) < 0.1) return 1 - smoothstep(HAND, HAND * 1.4, length((p - full.xy * float2(0.5, 1)) * float2(0.7, 1)) * full.w);
                    float2 off = (p - full.xy * 0.5 - lens.y * orbit.xy / max(orbit.z, 0.05)) * full.w;
                    return 1 - smoothstep(BODY, BODY * 1.4, length(off * float2(1.5, off.y < 0 ? 1.4 : 1)));
                }

                float rooted(float2 p)
                {
                    return max(central(p), smoothstep(0.9, 0.95, p.y * full.w) * (1 - smoothstep(NEARBY, NEARBY * 1.4, abs(p.x * full.w - full.x * full.w * 0.5))));
                }

                float settled(float4 zone)
                {
                    return max(smoothstep(0.3, 0.9, zone.x), zone.y);
                }

                float2 steady(float2 votes)
                {
                    return smoothstep(CAREFUL, CAREFUL * 2, votes);
                }

                float covered(Texture2D<float2> matte, float2 at, float reach)
                {
                    float2 uv = at * full.zw, o = reach * full.zw;
                    float a = max(matte.SampleLevel(lin, uv + o, 0).y, matte.SampleLevel(lin, uv - o, 0).y);
                    float b = max(matte.SampleLevel(lin, uv + float2(o.x, -o.y), 0).y, matte.SampleLevel(lin, uv + float2(-o.x, o.y), 0).y);
                    return max(a, b);
                }

                [numthreads(8, 8, 1)]
                void CSJudge(uint3 id : SV_DispatchThreadID)
                {
                    static const int2 around[PATCH] = { int2(0, 0), int2(2, 1), int2(-1, 2), int2(-2, -1), int2(1, -2), int2(4, -1), int2(1, 4), int2(-4, 1), int2(-1, -4) };
                    int2 at = int2(id.xy), most = int2(full.xy) - 1;
                    float2 p = at + 0.5;
                    float near = nearCells.SampleLevel(lin, cellUvFull(p), 0).x;
                    float2 q = placedFull(p, fitNow[uint2(0, 0)], fitNow[uint2(1, 0)].xyz, near);
                    float3 c = now[at].rgb;
                    float moved = length(q - p);
                    float2 drawn = flowSeen.SampleLevel(lin, cellUvFull(p), 0).xy / lens.z;
                    float along = 1 - smoothstep(ASTRAY, ASTRAY * 2, length(drawn - q + p) / max(moved, 2));
                    float2 way = (q - p) * (NUDGE / max(moved, NUDGE));
                    float trust = saturate((lowPlate.SampleLevel(lin, q * full.zw, 0).a - KEPT) / (1 - KEPT)), tolerance = TOLERANCE + DOUBT * (1 - trust);
                    float world = 0, still = 0, self = 0, strange = 0, came = 0, sum = 0, free = 0, own = matteThen[at].y;
                    [loop] for (int k = 0; k < PATCH; k++)
                    {
                        int2 n = clamp(at + around[k], 0, most);
                        float3 d = now[n].rgb, apart = d - c;
                        float w = exp(-dot(apart, apart) * ALIKE);
                        still += w * away(lowThen, highThen, d, n + 0.5, TOLERANCE);
                        self += w * max(apartFrom(d, n + 0.5 + way, own), apartFrom(d, n + 0.5 - way, own));
                        strange += w * away(lowPlate, highPlate, d, n + 0.5 + q - p, tolerance);
                        float clear = w * saturate(1 - 2 * matteThen.SampleLevel(lin, (n + 0.5 + q - p) * full.zw, 0).y);
                        float miss = away(lowThen, highThen, d, n + 0.5 + q - p, TOLERANCE);
                        [branch] if (along > 0 && miss > 0) miss = lerp(miss, min(miss, away(lowThen, highThen, d, n + 0.5 + drawn, TOLERANCE)), along);
                        world += clear * miss;
                        came += w * miss;
                        free += clear;
                        sum += w;
                    }
                    still /= sum;
                    world /= max(free, 0.001);
                    self /= sum;
                    strange /= sum;
                    came /= sum;
                    float turned = fairness(fitNow[uint2(2, 0)].x) * saturate(moved - 0.75);
                    float2 slope = float2(bright(at + int2(2, 0), most) - bright(at - int2(2, 0), most), bright(at + int2(0, 2), most) - bright(at - int2(0, 2), most));
                    float steep = length(slope), crossed = lerp(moved, abs(dot(q - p, slope)) / max(steep, 1e-4), smoothstep(0.02, 0.06, steep));
                    float inside = within(q) ? 1 : 0, bare = saturate(free / sum * 2 - 0.5) * (1 - votesThen.SampleLevel(lin, q * full.zw, 0).z);
                    float odd = min(lerp(MOST, world, bare), strange), known = max(bare, trust), move = turned * inside;
                    float4 zoned = zoneBefore.SampleLevel(lin, cellUvFull(p), 0);
                    float2 zone = min(zoned.zw, 1);
                    float3 like = paletteThen[shelved(toned(c))].xyz;
                    float home = homely(p, zoned.w), proven = max(bare * (1 - home * zone.x), trust), others = 1 - home * zone.y * like.y * smoothstep(0.6, 0.9, like.x);
                    float usual = max(known, lerp(GUESS, 1, smoothstep(0.1, 0.4, habit.SampleLevel(lin, cellUvFull(p), 0))));
                    float front = move * lerp(1, saturate(crossed - 0.75), home) * usual * saturate((min(odd, self) - still * 3) * 25 - 0.4);
                    float back = move * others * max(saturate(free / sum * 2 - 0.5) * saturate((min(self, still) - came * 3) * 25 - 0.4), proven * saturate((still - odd * 3) * 25 - 0.4));
                    float stood = votesThen[at].x * (1 - saturate(still * 20 - 0.3)) * (1 - FORGET * turned);
                    float went = inside * votesThen.SampleLevel(lin, q * full.zw, 0).y * (1 - saturate(min(came, strange) * 20 - 0.3));
                    float panel = panels[at].x;
                    stood = saturate(stood + CAREFUL * front - LEARNING * back);
                    went = saturate(went + CAREFUL * back - LEARNING * front) * (1 - panel) * others;
                    float foreign = inside * usual * saturate(odd * 25 - 0.4) * (1 - steady(went).x), matched = inside * max(proven * (1 - saturate(odd * 40 - 0.2)), trust * (1 - saturate(strange * 40 - 0.2))) * (1 - max(steady(stood).x, panel));
                    votesOut[at] = float4(stood, went, foreign, matched);
                }

                Texture2D<float4> votesIn : register(t1);
                RWTexture2D<float4> lessOut : register(u1);

                [numthreads(8, 8, 1)]
                void CSHalve(uint3 id : SV_DispatchThreadID)
                {
                    int2 most = int2(full.xy) - 1;
                    float4 votes = 0;
                    float3 c = 0;
                    [unroll] for (int k = 0; k < 4; k++)
                    {
                        int2 n = min(int2(id.xy) * 2 + int2(k & 1, k >> 1), most);
                        float4 v = votesIn[n];
                        votes += float4(steady(v.xy), v.zw) * 0.25;
                        c += now[n].rgb * 0.25;
                    }
                    votesOut[id.xy] = votes;
                    lessOut[id.xy] = float4(c, 1);
                }

                Texture2D<float4> votesFirst : register(t2);

                [numthreads(8, 8, 1)]
                void CSVote(uint3 id : SV_DispatchThreadID)
                {
                    int2 at = int2(id.xy), most = int2(args.yz) - 1;
                    float3 c = now[at].rgb;
                    float2 sum = 0;
                    float all_ = 0;
                    float2 kind = votesFirst[at].zw;
                    [loop] for (int k = 0; k < 9; k++)
                    {
                        int2 o = int2(k % 3 - 1, k / 3 - 1), n = at + o * int(args.x);
                        if (any(n < 0) || any(n > most)) continue;
                        float3 apart = now[n].rgb - c;
                        float2 other = votesFirst[n].zw;
                        float w = (o.x == 0 ? 2 : 1) * (o.y == 0 ? 2 : 1) * max(exp(-dot(apart, apart) * ALIKE), LOOSELY * kind.x * other.x);
                        w *= (1 - kind.x * other.y) * (1 - kind.y * other.x);
                        sum += w * votesIn[n].xy;
                        all_ += w;
                    }
                    votesOut[at] = float4(sum / all_, 0, 0);
                }

                float leaning(float2 votes)
                {
                    return (votes.x - votes.y) / (votes.x + votes.y + PRIOR);
                }

                Texture2D<float4> lessSeen : register(t3);
                Texture2D<float4> paletteSeen : register(t4);
                RWTexture2D<float4> coarseOut : register(u0);

                #define OWNED 0.6
                #define SURELY 0.85
                #define WORLDLY 0.95

                [numthreads(8, 8, 1)]
                void CSCoarse(uint3 id : SV_DispatchThreadID)
                {
                    float4 sum = 0;
                    [unroll] for (int k = 0; k < 16; k++)
                    {
                        float2 uv = (id.xy + (float2(k & 3, k >> 2) + 0.5) * 0.25) * grid.zw;
                        float4 own = votesFirst.SampleLevel(lin, uv, 0);
                        float2 like = paletteSeen[shelved(toned(lessSeen.SampleLevel(lin, uv, 0).rgb))].xy;
                        sum += float4(smoothstep(0.1, 0.4, leaning(votesIn.SampleLevel(lin, uv, 0).xy)), smoothstep(0.03, 0.2, own.x) - smoothstep(0.03, 0.2, own.y), like.y * smoothstep(OWNED, SURELY, like.x) * (1 - WORLDLY * own.w) * (1 - smoothstep(0.03, 0.2, own.y)), own.z);
                    }
                    coarseOut[id.xy] = sum / 16;
                }

                #define REACH 4
                #define ACROSS 7
                #define HELD 14
                #define EDGES 3
                #define BLOCKED 0.06

                Texture2D<float2> coarseIn : register(t0);
                Texture2D<float2> habitIn : register(t1);
                RWTexture2D<float4> zoneOut : register(u0);

                [numthreads(8, 8, 1)]
                void CSZone(uint3 id : SV_DispatchThreadID)
                {
                    static const int2 ways[8] = { int2(1, 0), int2(1, 1), int2(0, 1), int2(-1, 1), int2(-1, 0), int2(-1, -1), int2(0, -1), int2(1, -1) };
                    int2 at = int2(id.xy);
                    float2 uv = (at + 0.5) * grid.zw;
                    int across = length(orbit.xyz) < 0.1 ? HELD : ACROSS;
                    float core = habitIn[at].y, all_ = 1, ring = 0, inside = 0, believed = 1 - smoothstep(0.12, 0.24, length(orbit.xyz)), hits[8];
                    [loop] for (int k = 0; k < 8; k++)
                    {
                        float hit = 0;
                        [loop] for (int far = 1; far <= across; far++)
                        {
                            int2 n = at + ways[k] * far;
                            if (n.y >= int(grid.y)) hit = 1;
                            if (any(n < 0) || any(n >= int2(grid.xy))) break;
                            if (coarseIn[n].y < -BLOCKED) break;
                            hit = max(hit, max(coarseIn[n].x * believed, coarseIn[n].y * EDGES));
                            if (far > 1) continue;
                            core += habitIn[n].y * 0.5;
                            all_ += 0.5;
                        }
                        hits[k] = saturate(hit * 1.5);
                    }
                    [unroll] for (int i = 0; i < 4; i++) inside += min(hits[i], hits[i + 4]);
                    [loop] for (int y = -REACH; y <= REACH; y++)
                        [loop] for (int x = -REACH; x <= REACH; x++)
                        {
                            float2 o = float2(x, y) * 2, n = uv + (o + 0.5) * grid.zw;
                            float2 seen = coarseIn.SampleLevel(lin, n, 0);
                            float front = saturate(max(max(seen.x, seen.y * EDGES), habitIn.SampleLevel(lin, n, 0).y) * 3 - 0.2), away_ = length(o);
                            ring = max(ring, front * saturate(2 - away_ / REACH));
                        }
                    float2 p = uv * full.xy;
                    zoneOut[at] = float4(coarseIn[at].y < -BLOCKED ? 0 : smoothstep(1.4, 2.4, inside), core / all_, max(ring, central(p)), 0);
                }

                Texture2D<float4> zoneFirst : register(t0);
                Texture2D<float4> zoneOld : register(t1);
                Texture2D<float4> tints : register(t2);

                #define GROWN 0.8
                #define ENCLOSED 9
                #define ATTACHED 2

                #define TINTED 0.4
                #define COLOURED 0.7

                float solid(int2 at)
                {
                    int2 n = clamp(at, 0, int2(grid.xy) - 1);
                    float2 zone = zoneFirst[n].xy;
                    return max(max(smoothstep(0.3, 0.9, zone.x), smoothstep(0.5, 0.8, zone.y)), smoothstep(TINTED, COLOURED, tints[n].z * smoothstep(0.1, 0.4, tints[n].w)) * homely((n + 0.5) * grid.zw * full.xy, 1));
                }

                [numthreads(8, 8, 1)]
                void CSGrow(uint3 id : SV_DispatchThreadID)
                {
                    static const int2 ways[8] = { int2(1, 0), int2(1, 1), int2(0, 1), int2(-1, 1), int2(-1, 0), int2(-1, -1), int2(0, -1), int2(1, -1) };
                    int2 at = int2(id.xy);
                    float own = solid(at), beside = own, attached = own, root = rooted((id.xy + 0.5) * grid.zw * full.xy);
                    [loop] for (int y = -ATTACHED; y <= ATTACHED; y++)
                        [loop] for (int x = -ATTACHED; x <= ATTACHED; x++)
                        {
                            int2 n = at + int2(x, y);
                            float other = solid(n);
                            attached = max(attached, other);
                            root = max(root, zoneOld[clamp(n, 0, int2(grid.xy) - 1)].y * 2);
                            if (max(abs(x), abs(y)) < 2) beside = max(beside, other * GROWN);
                        }
                    root = saturate(root);
                    float walls = 0;
                    [loop] for (int k = 0; k < 8; k++)
                    {
                        float wall = 0;
                        [loop] for (int far = 1; far <= ENCLOSED; far++)
                        {
                            int2 n = at + ways[k] * far;
                            if (any(n < 0) || any(n >= int2(grid.xy))) break;
                            wall = max(wall, solid(n));
                        }
                        walls += wall;
                    }
                    float deep = smoothstep(6.5, 7.5, walls) * root;
                    own *= root;
                    beside *= root;
                    attached *= root;
                    zoneOut[id.xy] = float4(beside, own, max(zoneFirst[id.xy].z, deep) + deep, attached);
                }

                Texture2D<float4> zoneLast : register(t3);
                RWTexture2D<uint> countOut : register(u0);
                Texture2D<float> matteFresh : register(t2);

                [numthreads(8, 8, 1)]
                void CSCount(uint3 id : SV_DispatchThreadID)
                {
                    int2 at = int2(id.xy) * 4 + int2(args.xy);
                    if (any(at >= int2(full.xy))) return;
                    float2 p = at + 0.5;
                    float4 zone = zoneLast.SampleLevel(lin, cellUvFull(p), 0);
                    if (zone.z * homely(p, zone.w) < 0.1) return;
                    float2 proof = steady(votesIn[at].xy);
                    float front = matteFresh[at];
                    bool own = (front > 0.7 && proof.x > 0.5) || (zone.y > 0.8 && proof.y < 0.1), other = front < 0.2 && proof.x < 0.1 && (proof.y > 0.5 || max(zone.w, central(p)) < 0.1);
                    if (other) InterlockedAdd(countOut[TOTAL], 1);
                    if (own || other) InterlockedAdd(countOut[shelved(toned(now[at].rgb))], own ? 65536 : 1);
                }

                #define ENOUGH 6
                #define FAVOUR 5
                #define RARE 0.002

                Texture2D<float2> learnedThen : register(t0);
                RWTexture2D<float2> learnedOut : register(u0);
                RWTexture2D<uint> counted : register(u1);

                [numthreads(8, 8, 1)]
                void CSLearn(uint3 id : SV_DispatchThreadID)
                {
                    uint fresh = counted[id.xy];
                    counted[id.xy] = 0;
                    learnedOut[id.xy] = sound(float4(learnedThen[id.xy], 0, 0)).xy * args.x + float2(fresh >> 16, fresh & 65535);
                }

                RWTexture2D<float4> paletteOut : register(u0);

                [numthreads(8, 8, 1)]
                void CSPalette(uint3 id : SV_DispatchThreadID)
                {
                    int3 own = int3(id.x / WARMTHS + id.y / GREENS * SHELVES, id.x % WARMTHS, id.y % GREENS), most = int3(TONES, WARMTHS, GREENS) - 1;
                    float2 sum = 0;
                    [loop] for (int k = 0; k < 27; k++)
                    {
                        int3 o = int3(k % 3, k / 3 % 3, k / 9) - 1, n = own + o;
                        if (any(n < 0) || any(n > most)) continue;
                        sum += learnedThen[shelved(n)] * exp2(-dot(o, o));
                    }
                    float share = learnedThen[id.xy].y / max(learnedThen[TOTAL].y, 1);
                    sum.x *= FAVOUR;
                    float total = sum.x + sum.y, like = sum.x / max(total, 1e-3);
                    paletteOut[id.xy] = float4(like, total / (total + ENOUGH), smoothstep(RARE, RARE * 4, share) * (1 - smoothstep(0.2, 0.5, like)), 0);
                }

                #define PULL 0.4
                #define BIAS 0.6

                Texture2D<float4> palette : register(t2);
                Texture2D<float4> zoneThen : register(t3);
                Texture2D<float2> panelsFound : register(t5);
                Texture2D<float4> votesOwn : register(t6);
                Texture2D<float4> lessIn : register(t4);
                RWTexture2D<float> beliefOut : register(u0);

                [numthreads(8, 8, 1)]
                void CSBelief(uint3 id : SV_DispatchThreadID)
                {
                    float4 own = votesOwn[id.xy];
                    float3 c = now[id.xy].rgb;
                    int2 most = int2(args.yz) - 1;
                    float2 at = id.xy * 0.5 - 0.25, low = floor(at), part = at - low, votes = 0;
                    float sum = 0;
                    [unroll] for (int k = 0; k < 4; k++)
                    {
                        int2 o = int2(k & 1, k >> 1), n = clamp(int2(low) + o, 0, most);
                        float3 apart = lessIn[n].rgb - c;
                        float w = (o.x ? part.x : 1 - part.x) * (o.y ? part.y : 1 - part.y) * (0.02 + exp(-dot(apart, apart) * ALIKE));
                        votes += w * votesIn[n].xy;
                        sum += w;
                    }
                    votes *= float2(1 - own.w, 1) / sum;
                    float2 p = id.xy + 0.5;
                    float4 like = palette[shelved(toned(c))];
                    float4 zone = zoneThen.SampleLevel(lin, cellUvFull(p), 0);
                    float body = settled(zone);
                    float bias = BIAS * body * (1 - like.z);
                    votes += homely(p, zone.w) * max(PULL * float2(like.y * saturate(like.x * 2 - 1) * zone.w * (1 - own.w), like.z * min(zone.z, 1)), float2(bias, 0));
                    float2 proof = steady(own.xy);
                    float belief = proof.x * (1 - own.w) - proof.y;
                    beliefOut[id.xy] = max(lerp(leaning(votes), belief, 0.75 * abs(belief)), panelsFound[id.xy].x);
                }

                Texture2D<float> beliefIn : register(t1);
                Texture2D<float> habitual : register(t5);
                Texture2D<float4> judgedOwn : register(t4);
                RWTexture2D<float2> matteOut : register(u0);

                [numthreads(8, 8, 1)]
                void CSMatte(uint3 id : SV_DispatchThreadID)
                {
                    int2 at = int2(id.xy), most = int2(full.xy) - 1;
                    float2 p = at + 0.5;
                    float3 c = now[at].rgb;
                    float sum = 0, all_ = 0, proof = lerp(UNUSUAL, LEAST, smoothstep(SELDOM, SELDOM + 0.2, habitual.SampleLevel(lin, cellUvFull(p), 0)));
                    [unroll] for (int k = 0; k < 9; k++)
                    {
                        int2 o = int2(k % 3 - 1, k / 3 - 1), n = clamp(at + o, 0, most);
                        float3 apart = now[n].rgb - c;
                        float w = (o.x == 0 ? 2 : 1) * (o.y == 0 ? 2 : 1) * (0.05 + exp(-dot(apart, apart) * ALIKE));
                        sum += w * smoothstep(proof, proof + 0.2, beliefIn[n]);
                        all_ += w;
                    }
                    float4 zone = zoneThen.SampleLevel(lin, cellUvFull(p), 0);
                    float front = sum / all_, near = homely(p, zone.w), filled = zone.z - 1, solid_ = zone.y, own = steady(judgedOwn[at].xy).x, about = 0;
                    [branch] if (near > 0)
                    {
                        [unroll] for (int i = 0; i < 8; i++)
                        {
                            static const int2 far[8] = { int2(3, 0), int2(2, 2), int2(0, 3), int2(-2, 2), int2(-3, 0), int2(-2, -2), int2(0, -3), int2(2, -2) };
                            about += step(proof + 0.1, beliefIn[clamp(at + far[i], 0, most)]) / 8;
                        }
                        front = lerp(front, front * lerp(smoothstep(0.1, 0.35, about), 1, own), near);
                        front = max(front, near * max(solid_ * smoothstep(0.5, 0.75, about), smoothstep(0.4, 0.9, filled) * smoothstep(0.35, 0.6, palette[shelved(toned(c))].x)));
                    }
                    matteOut[at] = float2(front, front * (1 - near * palette[shelved(toned(c))].z * (1 - max(own, solid_))));
                }

                #define TRUST 0.25
                #define FADE 0.025
                #define STRAYED 0.01
                #define HABIT 0.7
                #define LONGER 3
                #define BESIDE 6

                Texture2D<float2> matteNow : register(t1);
                Texture2D<float4> plateThen : register(t2);
                Texture2D<float2> nearNow : register(t3);
                Texture2D<float4> fitDone : register(t4);
                Texture2D<float> beliefNow : register(t5);
                Texture2D<float4> votesNow : register(t6);
                Texture2D<float2> panelsNow : register(t7);
                RWTexture2D<float4> plateOut : register(u0);

                #define CLEANED 0.5

                Texture2D<float4> paletteNow : register(t8);
                Texture2D<float4> zoneNow : register(t9);

                float2 copied(float3 c)
                {
                    float3 like = paletteNow[shelved(toned(c))].xyz;
                    return float2(like.y * smoothstep(0.55, 0.85, like.x), like.z);
                }

                [numthreads(8, 8, 1)]
                void CSPlate(uint3 id : SV_DispatchThreadID)
                {
                    int2 at = int2(id.xy) - int2(beyond.xy);
                    float2 p = at + 0.5;
                    float near = nearNow.SampleLevel(lin, cellUvFull(clamp(p, 0, full.xy)), 0).x;
                    float2 q = placedFull(p, fitDone[uint2(0, 0)], fitDone[uint2(1, 0)].xyz, near);
                    float2 uv = (q + beyond.xy) * beyond.zw;
                    float4 old = all(uv > 0) && all(uv < 1) ? plateThen.SampleLevel(lin, uv, 0) : 0;
                    float strayed = length(q - placedFull(p, fitDone[uint2(0, 0)], 0, 0));
                    old = sound(old) * lasting(fitDone[uint2(2, 0)].x);
                    old *= max(exp(-length(q - p) * FADE), min(KEPT / max(old.a, 0.01), 1)) * exp(-strayed * STRAYED);
                    if (any(p < 0) || any(p > full.xy))
                    {
                        plateOut[id.xy] = sound(old);
                        return;
                    }
                    float cover = covered(matteNow, p, 1.5);
                    float4 zone = zoneNow.SampleLevel(lin, cellUvFull(p), 0);
                    float beside = homely(p, zone.w) * min(zone.z, 1);
                    if (beside * old.a > 0.01) old *= 1 - CLEANED * beside * copied(old.rgb / old.a).x;
                    float sure = min(max(old.a, TRUST) + max((1 - beside) * TRUST, saturate(-beliefNow[at] * 3)), 1);
                    float adopt = (1 - smoothstep(0.05, 0.3, cover)) * (1 - votesNow[at].z * smoothstep(0.05, 0.3, covered(matteNow, p, BESIDE))) * (1 - panelsNow[at].y) * smoothstep(0.05, 0.3, now[at].a);
                    float2 like = copied(now[at].rgb);
                    adopt *= 1 - max(beside * like.x, central(p) * (1 - like.y)) * (1 - steady(votesNow[at].xy).y);
                    plateOut[id.xy] = sound(lerp(old, float4(now[at].rgb, 1) * sure, adopt));
                }

                #define SIGHTS 24
                #define UNSEEN 0.15

                Texture2D<float4> plateDone : register(t0);
                Texture2D<float> aroundIn : register(t0);
                RWTexture2D<float> aroundOut : register(u0);

                [numthreads(8, 8, 1)]
                void CSAround(uint3 id : SV_DispatchThreadID)
                {
                    bool side = (id.y & 1) == 0, first = id.y < 2;
                    float along = (id.x + 0.5) / args.x, far = 0;
                    [loop] for (int k = 0; k < SIGHTS; k++)
                    {
                        float out_ = (k + 1.0) / SIGHTS * (side ? beyond.x : beyond.y) - 1;
                        float2 p = side ? float2(first ? -out_ : full.x + out_, along * full.y) : float2(along * full.x, first ? -out_ : full.y + out_);
                        if (plateDone.SampleLevel(lin, (p + beyond.xy) * beyond.zw, 0).a < UNSEEN) break;
                        far = out_;
                    }
                    aroundOut[id.xy] = far;
                }

                [numthreads(8, 8, 1)]
                void CSCalm(uint3 id : SV_DispatchThreadID)
                {
                    float sum = 0;
                    [loop] for (int k = -4; k <= 4; k++)
                    {
                        int3 n = clamp(int(id.x) + k + int3(-2, 0, 2), 0, int(args.x) - 1);
                        sum += (5 - abs(k)) * min(aroundIn[int2(n.x, id.y)], min(aroundIn[int2(n.y, id.y)], aroundIn[int2(n.z, id.y)]));
                    }
                    aroundOut[id.xy] = sum / 25;
                }

                Texture2D<float2> habitThen : register(t0);
                Texture2D<float4> cleanNow : register(t2);
                Texture2D<float2> coarseNow : register(t8);
                RWTexture2D<float> frozenOut : register(u0);
                RWTexture2D<float2> habitOut : register(u1);

                [numthreads(8, 8, 1)]
                void CSFrozen(uint3 id : SV_DispatchThreadID)
                {
                    float2 sum = 0;
                    [unroll] for (int k = 0; k < 16; k++)
                    {
                        int2 at = min(int2((id.xy + (float2(k & 3, k >> 2) + 0.5) * 0.25) * 4 / lens.z), int2(full.xy) - 1);
                        sum += float2(max(matteNow[at].x, saturate(2 - 2 * cleanNow.SampleLevel(lin, (at + 0.5) * full.zw, 0).a)), max(matteNow[at].x, smoothstep(LEAST, LEAST + 0.2, beliefNow[at])));
                    }
                    sum /= 16;
                    frozenOut[id.xy] = sum.x;
                    sum.x = max(coarseNow[id.xy].x, zoneNow[id.xy].x);
                    habitOut[id.xy] = lerp(sum.yx, sound(float4(habitThen[id.xy], 0, 0)).xy, exp(-args.x / float2(HABIT, LONGER)));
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
                """;
    }
}
