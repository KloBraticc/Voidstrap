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
                        turn = kind == 0 || probe ? prior(0) : kind == 1 ? float4(due, 0) : seeds[uint2(0, kind - 2)];
                        step = kind == 0 || probe ? prior(1).xyz : kind == 1 ? slid + cross(centre, due) : seeds[uint2(1, kind - 2)].xyz;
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
                            solve(whole, turn, step, raised, probe ? FREE : 1, !fresh, last.z, kind == 1 && guess.w > 0 && prior(3).w >= PROVEN, dm, dt, dl, doubt);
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
                        fitOut[uint2(2, kind)] = float4(state, prior(4).w == 1 ? prior(0).w : 0, 0);
                        fitOut[uint2(3, kind)] = prior(3).w;
                        fitOut[uint2(4, kind)] = float4(raised, 0, prior(4).y, kind);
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
                    float4 m = sound(choices[uint2(0, best)]), lift = sound(choices[uint2(4, best)]);
                    if (best == 1 && !zoomed) m.w = lift.w = 0;
                    fitOut[uint2(0, 0)] = m;
                    [unroll] for (uint k = 1; k < 3; k++) fitOut[uint2(k, 0)] = sound(choices[uint2(k, best)]);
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
                    depthOut[id.xy] = sound(float4(near * both, both, 0, 0)).xy;
                }

                #define FAR 0.3

                Texture2D<float2> depthIn : register(t0);
                Texture2D<float> lumaIn : register(t1);
                Texture2D<float4> fitSolved : register(t2);
                Texture2D<float> frozenBefore : register(t3);
                RWTexture2D<float2> spreadOut : register(u0);

                [numthreads(8, 8, 1)]
                void CSSpread(uint3 id : SV_DispatchThreadID)
                {
                    float2 sum = float2(FAR, 1) * 0.002;
                    [loop] for (int i = 0; i < 16; i++)
                    {
                        float2 d = depthIn[uint2((i + 0.5) / 16 * grid.x, id.y)];
                        sum += d * min(1, 60 / max(d.y, 1e-3)) * 0.0005;
                    }
                    float centre = lumaIn.SampleLevel(lin, (id.xy + 0.5) * grid.zw, 0), clear = 1 - saturate(frozenBefore[id.xy] * 2);
                    [loop] for (int ring = 0; ring < 6; ring++)
                    {
                        int step = ring == 0 ? 0 : 1 << (ring - 1);
                        [loop] for (int k = 0; k < (ring == 0 ? 1 : 8); k++)
                        {
                            static const int2 around[8] = { int2(1, 0), int2(1, 1), int2(0, 1), int2(-1, 1), int2(-1, 0), int2(-1, -1), int2(0, -1), int2(1, -1) };
                            int2 q = int2(id.xy) + around[k] * step;
                            if (any(q < 0) || any(q >= int2(grid.xy))) continue;
                            float2 d = depthIn[q];
                            float w = min(1, 60 / max(d.y, 1e-3)) * exp(-12 * clear * abs(lumaIn.SampleLevel(lin, (q + 0.5) * grid.zw, 0) - centre)) * (1.02 - saturate(frozenBefore[q] * 2)) / (1 + step * step * 3);
                            sum += w * d;
                        }
                    }
                    spreadOut[id.xy] = float2(max(sum.x / sum.y + fitSolved[uint2(4, 0)].y, 0), sum.y);
                }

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

                Texture2D<float4> now : register(t0);
                Texture2D<float4> lowThen : register(t1);
                Texture2D<float4> highThen : register(t2);
                Texture2D<float4> votesThen : register(t3);
                Texture2D<float> matteThen : register(t4);
                Texture2D<float2> nearCells : register(t5);
                Texture2D<float4> fitNow : register(t6);
                Texture2D<float4> lowPlate : register(t7);
                Texture2D<float4> highPlate : register(t8);
                Texture2D<float4> lowNow : register(t9);
                Texture2D<float4> highNow : register(t10);
                Texture2D<float> habit : register(t11);
                Texture2D<float2> panels : register(t12);
                RWTexture2D<float4> votesOut : register(u0);

                float away(Texture2D<float4> low, Texture2D<float4> high, float3 c, float2 at, float tolerance)
                {
                    float2 uv = at * full.zw;
                    float3 off = max(max(low.SampleLevel(lin, uv, 0).rgb - c, c - high.SampleLevel(lin, uv, 0).rgb) - tolerance, 0);
                    return min(max(off.x, max(off.y, off.z)), MOST);
                }

                float apartFrom(float3 c, float2 at, float own)
                {
                    return away(lowNow, highNow, c, at, TOLERANCE) * saturate(1 - matteThen.SampleLevel(lin, at * full.zw, 0) + own);
                }

                bool within(float2 p)
                {
                    return all(p > 2) && all(p < full.xy - 2);
                }

                float2 steady(float2 votes)
                {
                    return smoothstep(CAREFUL, CAREFUL * 2, votes);
                }

                float covered(Texture2D<float> matte, float2 at, float reach)
                {
                    float2 uv = at * full.zw, o = reach * full.zw;
                    float a = max(matte.SampleLevel(lin, uv + o, 0), matte.SampleLevel(lin, uv - o, 0));
                    float b = max(matte.SampleLevel(lin, uv + float2(o.x, -o.y), 0), matte.SampleLevel(lin, uv + float2(-o.x, o.y), 0));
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
                    float2 way = (q - p) * (NUDGE / max(moved, NUDGE));
                    float trust = saturate((lowPlate.SampleLevel(lin, q * full.zw, 0).a - KEPT) / (1 - KEPT)), tolerance = TOLERANCE + DOUBT * (1 - trust);
                    float world = 0, still = 0, self = 0, strange = 0, came = 0, sum = 0, free = 0, own = matteThen[at];
                    [loop] for (int k = 0; k < PATCH; k++)
                    {
                        int2 n = clamp(at + around[k], 0, most);
                        float3 d = now[n].rgb, apart = d - c;
                        float w = exp(-dot(apart, apart) * ALIKE);
                        still += w * away(lowThen, highThen, d, n + 0.5, TOLERANCE);
                        self += w * max(apartFrom(d, n + 0.5 + way, own), apartFrom(d, n + 0.5 - way, own));
                        strange += w * away(lowPlate, highPlate, d, n + 0.5 + q - p, tolerance);
                        float clear = w * saturate(1 - 2 * matteThen.SampleLevel(lin, (n + 0.5 + q - p) * full.zw, 0));
                        float miss = away(lowThen, highThen, d, n + 0.5 + q - p, TOLERANCE);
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
                    float inside = within(q) ? 1 : 0, bare = saturate(free / sum * 2 - 0.5) * (1 - votesThen.SampleLevel(lin, q * full.zw, 0).z);
                    float odd = min(lerp(MOST, world, bare), strange), known = max(bare, trust), move = turned * inside;
                    float usual = max(known, lerp(GUESS, 1, smoothstep(0.1, 0.4, habit.SampleLevel(lin, cellUvFull(p), 0))));
                    float front = move * usual * saturate((min(odd, self) - still * 3) * 25 - 0.4);
                    float back = move * max(saturate((min(self, still) - came * 3) * 25 - 0.4), known * saturate((still - odd * 3) * 25 - 0.4));
                    float stood = votesThen[at].x * (1 - saturate(still * 20 - 0.3)) * (1 - FORGET * turned);
                    float went = inside * votesThen.SampleLevel(lin, q * full.zw, 0).y * (1 - saturate(min(came, strange) * 20 - 0.3));
                    float panel = panels[at].x;
                    stood = saturate(stood + CAREFUL * front - LEARNING * back);
                    went = saturate(went + CAREFUL * back - LEARNING * front) * (1 - panel);
                    float foreign = inside * usual * saturate(odd * 25 - 0.4) * (1 - steady(went).x), matched = inside * known * (1 - saturate(odd * 40 - 0.2)) * (1 - max(steady(stood).x, panel));
                    votesOut[at] = float4(stood, went, foreign, matched);
                }

                Texture2D<float4> votesIn : register(t1);
                Texture2D<float4> votesFirst : register(t2);

                [numthreads(8, 8, 1)]
                void CSVote(uint3 id : SV_DispatchThreadID)
                {
                    int2 at = int2(id.xy), most = int2(full.xy) - 1;
                    float3 c = now[at].rgb;
                    float2 sum = 0;
                    float all_ = 0;
                    float2 kind = votesFirst[at].zw;
                    [loop] for (int k = 0; k < 9; k++)
                    {
                        int2 o = int2(k % 3 - 1, k / 3 - 1), n = at + o * int(args.x);
                        if (any(n < 0) || any(n > most)) continue;
                        float3 apart = now[n].rgb - c;
                        float w = (o.x == 0 ? 2 : 1) * (o.y == 0 ? 2 : 1) * max(exp(-dot(apart, apart) * ALIKE), LOOSELY * kind.x * votesFirst[n].z);
                        w *= (1 - kind.x * votesFirst[n].w) * (1 - kind.y * votesFirst[n].z);
                        float2 votes = votesIn[n].xy;
                        if (args.x == 1) votes = steady(votes);
                        sum += w * votes;
                        all_ += w;
                    }
                    votesOut[at] = float4(sum / all_, 0, 0);
                }

                Texture2D<float2> panelsFound : register(t3);
                RWTexture2D<float> beliefOut : register(u0);

                [numthreads(8, 8, 1)]
                void CSBelief(uint3 id : SV_DispatchThreadID)
                {
                    float4 own = votesFirst[id.xy];
                    float2 all_ = votesIn[id.xy].xy * float2(1 - own.w, 1);
                    float2 proof = steady(own.xy);
                    float belief = proof.x * (1 - own.w) - proof.y, vote = (all_.x - all_.y) / (all_.x + all_.y + PRIOR);
                    beliefOut[id.xy] = max(lerp(vote, belief, 0.75 * abs(belief)), panelsFound[id.xy].x);
                }

                Texture2D<float> beliefIn : register(t1);
                Texture2D<float> habitual : register(t2);
                RWTexture2D<float> matteOut : register(u0);

                [numthreads(8, 8, 1)]
                void CSMatte(uint3 id : SV_DispatchThreadID)
                {
                    int2 at = int2(id.xy), most = int2(full.xy) - 1;
                    float3 c = now[at].rgb;
                    float sum = 0, all_ = 0, proof = lerp(UNUSUAL, LEAST, smoothstep(SELDOM, SELDOM + 0.2, habitual.SampleLevel(lin, cellUvFull(at + 0.5), 0)));
                    [unroll] for (int k = 0; k < 9; k++)
                    {
                        int2 o = int2(k % 3 - 1, k / 3 - 1), n = clamp(at + o, 0, most);
                        float3 apart = now[n].rgb - c;
                        float w = (o.x == 0 ? 2 : 1) * (o.y == 0 ? 2 : 1) * (0.05 + exp(-dot(apart, apart) * ALIKE));
                        sum += w * smoothstep(proof, proof + 0.2, beliefIn[n]);
                        all_ += w;
                    }
                    matteOut[at] = sum / all_;
                }

                #define TRUST 0.25
                #define FADE 0.025
                #define ASTRAY 0.01
                #define LOOKS 16
                #define AROUND 0.05
                #define HABIT 0.7
                #define BESIDE 6

                Texture2D<float> matteNow : register(t1);
                Texture2D<float4> plateThen : register(t2);
                Texture2D<float2> nearNow : register(t3);
                Texture2D<float4> fitDone : register(t4);
                Texture2D<float> beliefNow : register(t5);
                Texture2D<float4> votesNow : register(t6);
                Texture2D<float2> panelsNow : register(t7);
                RWTexture2D<float4> plateOut : register(u0);

                float copied(float2 p, float3 c)
                {
                    float mine = 0, theirs = 0;
                    [loop] for (int i = 0; i < LOOKS; i++)
                    {
                        float a = i * 2.4 + args.x + dot(p, float2(1.7, 2.9)), r = sqrt((i + 0.5) / LOOKS) * AROUND * full.x;
                        float2 uv = (p + float2(cos(a), sin(a)) * r) * full.zw;
                        if (any(uv < 0) || any(uv > 1)) continue;
                        float3 off = abs(now.SampleLevel(pnt, uv, 0).rgb - c);
                        float alike = saturate(1.6 - max(off.x, max(off.y, off.z)) * 16), front = matteNow.SampleLevel(pnt, uv, 0);
                        mine = max(mine, alike * saturate(front * 4 - 3));
                        theirs = max(theirs, alike * saturate(1 - front * 4));
                    }
                    return saturate(mine - theirs * 2);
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
                    old *= max(exp(-length(q - p) * FADE), min(KEPT / max(old.a, 0.01), 1)) * exp(-strayed * ASTRAY);
                    if (any(p < 0) || any(p > full.xy))
                    {
                        plateOut[id.xy] = sound(old);
                        return;
                    }
                    float cover = covered(matteNow, p, 1.5);
                    if (cover > 0.05 && old.a > 0.01) old *= 1 - cover * (1 - panelsNow[at].y) * copied(p, old.rgb / old.a);
                    float sure = min(old.a + max(TRUST, saturate(-beliefNow[at] * 3)), 1);
                    float adopt = (1 - smoothstep(0.05, 0.3, cover)) * (1 - votesNow[at].z * smoothstep(0.05, 0.3, covered(matteNow, p, BESIDE))) * (1 - panelsNow[at].y);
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

                Texture2D<float> habitThen : register(t0);
                RWTexture2D<float> frozenOut : register(u0);
                RWTexture2D<float> habitOut : register(u1);

                [numthreads(8, 8, 1)]
                void CSFrozen(uint3 id : SV_DispatchThreadID)
                {
                    float2 sum = 0;
                    [unroll] for (int k = 0; k < 16; k++)
                    {
                        int2 at = min(int2((id.xy + (float2(k & 3, k >> 2) + 0.5) * 0.25) * 4 / lens.z), int2(full.xy) - 1);
                        sum += float2(matteNow[at], max(matteNow[at], smoothstep(LEAST, LEAST + 0.2, beliefNow[at])));
                    }
                    sum /= 16;
                    frozenOut[id.xy] = sum.x;
                    habitOut[id.xy] = lerp(sum.y, sound(habitThen[id.xy].xxxx).x, exp(-args.x / HABIT));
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
