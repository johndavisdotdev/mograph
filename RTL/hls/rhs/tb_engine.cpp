// C test of the engine's blocks (engine.cpp) chained as gen_engine.py joins them, against the CPU vectors: the HBM
// layout packed here as the host will pack it, eng_rd, the windows, eng_node, the units, combine (its two halves are
// checked against it by Measurement 18's co-simulation), eng_wr, and the results unpacked and compared.
// Build with -DBSSN_NPH=1 (the card's configuration). Usage: tb_engine <vector dir>...
#include <cmath>
#include <cstdio>
#include <cstring>
#include <map>
#include <string>
#include <vector>
#include "engine.cpp"

static std::vector<double> load(const std::string &path) {
  FILE *f = fopen(path.c_str(), "rb");
  if (!f) { fprintf(stderr, "cannot open %s\n", path.c_str()); exit(2); }
  fseek(f, 0, SEEK_END); long len = ftell(f); fseek(f, 0, SEEK_SET);
  std::vector<double> v(len / 8);
  if (fread(v.data(), 8, v.size(), f) != v.size()) exit(2);
  fclose(f);
  return v;
}
static std::map<std::string, double> meta(const std::string &path) {
  std::map<std::string, double> m;
  FILE *f = fopen(path.c_str(), "r");
  if (!f) { fprintf(stderr, "cannot open %s\n", path.c_str()); exit(2); }
  char k[64]; double v;
  while (fscanf(f, "%63s %lf", k, &v) == 2) m[k] = v;
  fclose(f);
  return m;
}
static w512 word(const double *d, int cnt) {
  w512 w = 0;
  for (int c = 0; c < cnt; c++) { unsigned long long b; memcpy(&b, &d[c], 8); w.range(64 * c + 63, 64 * c) = b; }
  return w;
}

static int check(const std::string &dir) {
  auto M = meta(dir + "/meta.txt");
  const int n = (int)M["n"], nv = (int)M["nv"], flags = (int)M["flags"];
  const long N = (long)n * n * n;
  const auto u = load(dir + "/u.f64"), k = load(dir + "/k.f64"), hamref = load(dir + "/ham.f64");
  const auto map = load(dir + "/map.f64"), mat = load(dir + "/mat.f64"), mouths = load(dir + "/mouths.f64"),
             ramps = load(dir + "/ramps.f64");
  // the HBM regions, node-major
  std::vector<w512> fa(N), fb(N), fc(N), gz((3 * n + 1) / 2 + 2 * N), gh(N), mw(2 * N);
  for (long p = 0; p < N; p++) {
    double f[NW];
    for (int w = 0; w < NW; w++) f[w] = wslot_e(w) < nv ? u[(long)wslot_e(w) * N + p] : 0.0;
    fa[p] = word(f, 8); fb[p] = word(f + 8, 8); fc[p] = word(f + 16, NW - 16);
  }
  for (int e = 0; e < 3 * n; e++) {
    double q[4] = {map[4 * e], map[4 * e + 1], map[4 * e + 2], map[4 * e + 3]};
    w512 &w = gz[e >> 1];
    for (int c = 0; c < 4; c++) { unsigned long long b; memcpy(&b, &q[c], 8); w.range(64 * ((e & 1) * 4 + c) + 63, 64 * ((e & 1) * 4 + c)) = b; }
  }
  const long base = (3 * n + 1) / 2;
  for (int kk = 0; kk < n; kk++)
    for (int j = 0; j < n; j++)
      for (int i = 0; i < n; i++) {
        const long p = ((long)kk * n + j) * n + i;
        const double X[3] = {map[4 * i], map[4 * (n + j)], map[4 * (2 * n + kk)]};
        const Gauge G = gauge_node(X, mouths.data(), ramps.data(), M["sigma"], M["sigmain"], M["eta"], flags);
        double q[24] = {0};
        q[0] = G.sigma; q[1] = G.gw; q[2] = G.gOm; q[9] = G.K0;
        for (int a = 0; a < 3; a++) { q[3 + a] = G.gs[a]; q[6 + a] = G.gv[a]; q[10 + a] = G.Gt0[a]; q[13 + a] = G.be0[a]; q[16 + a] = G.tc[a]; }
        for (int c = 0; c < 2; c++) gz[base + 2 * p + c] = word(q + 8 * c, 8);
        gh[p] = word(q + 16, 8);
        double m[16] = {0};
        if ((flags & F_HYDRO) && (long)mat.size() >= 10 * N)
          for (int f = 0; f < 10; f++) m[f] = mat[f * N + p];
        mw[2 * p] = word(m, 8); mw[2 * p + 1] = word(m + 8, 8);
      }
  // the blocks, in order (C streams are unbounded, so each block runs whole in turn)
  hls::stream<double> in[NW], out[NW], btap[3], hout;
  hls::stream<Gauge> gin; hls::stream<MapE> min; hls::stream<Mat> mtin;
  hls::stream<Lines> ln[NW]; hls::stream<NodeIn> nin[NW]; hls::stream<Deriv> dv[NW]; hls::stream<NodeC> cin;
  eng_rd(fa.data(), fb.data(), fc.data(), gz.data(), gh.data(), mw.data(), in, gin, min, mtin, n, nv, flags);
#define TWIN_C(w) eng_win_c(in[w], ln[w], n);
#define TWIN_P(w) eng_win_p(in[w], ln[w], n);
#define TWIN_T(w) eng_win_t(in[w], ln[w], btap[w - BET], n);
#define TWIN(w, v, W, K) TWIN_##W(w)
  WFIELDS(TWIN)
  eng_node(btap, gin, min, nin, cin, n);
#define TUNIT_FULL(w) eng_unit_full(ln[w], nin[w], dv[w], n);
#define TUNIT_D1(w) eng_unit_d1(ln[w], nin[w], dv[w], n);
#define TUNIT_PLAIN(w) eng_unit_plain(ln[w], nin[w], dv[w], n);
#define TUNIT(w, v, W, K) TUNIT_##K(w)
  WFIELDS(TUNIT)
  const Params P{M["sigma"], M["sigmain"], M["eta"], M["chifloor"]};
  combine(dv, cin, mtin, out, hout, n, flags, P);
  std::vector<w512> ka(N), kb(N), kc(N);
  eng_wr(out, hout, ka.data(), kb.data(), kc.data(), n);
  // unpack and compare
  std::vector<double> res((long)NW * N), ham(N);
  for (long p = 0; p < N; p++)
    for (int w = 0; w < NW; w++) {
      const w512 &x = w < 8 ? ka[p] : w < 16 ? kb[p] : kc[p];
      unsigned long long b = x.range(64 * (w % 8) + 63, 64 * (w % 8)).to_uint64();
      memcpy(&res[(long)w * N + p], &b, 8);
      if (w == 16) { unsigned long long h = kc[p].range(64 * 7 + 63, 64 * 7).to_uint64(); memcpy(&ham[p], &h, 8); }
    }
  int fails = 0; double worst = 0;
  long left = 0;
  for (int i = 0; i < NW; i++) left += in[i].size() + ln[i].size() + nin[i].size() + dv[i].size() + out[i].size();
  left += gin.size() + min.size() + mtin.size() + cin.size() + hout.size() + btap[0].size() + btap[1].size() + btap[2].size();
  for (int w = 0; w < NW; w++) {
    const int v = wslot_e(w);
    if (v >= nv) continue;
    double sd = 0, sr = 0; long exact = 0;
    for (long p = 0; p < N; p++) {
      const double r = res[(long)w * N + p], ref = k[(long)v * N + p], d = r - ref;
      sd += d * d; sr += ref * ref; exact += memcmp(&r, &ref, 8) == 0;
    }
    const double rel = sr > 0 ? std::sqrt(sd / sr) : std::sqrt(sd);
    worst = std::fmax(worst, rel);
    if (rel > 1e-12) { fails++; printf("  v%-2d rel rms %.3e FAIL\n", v, rel); }
    else if (exact != N) printf("  v%-2d rel rms %.3e bit-identical %.2f%%\n", v, rel, 100.0 * exact / N);
  }
  if (flags & F_HAM) {
    double hd = 0, hr = 0;
    for (long p = 0; p < N; p++) { const double d = ham[p] - hamref[p]; hd += d * d; hr += hamref[p] * hamref[p]; }
    const double rel = hr > 0 ? std::sqrt(hd / hr) : std::sqrt(hd);
    printf("  ham rel rms %.3e%s\n", rel, rel <= 1e-12 ? "" : " FAIL");
    fails += rel > 1e-12;
  }
  printf("%s: n %d nv %d flags %d, engine blocks: worst rel rms %.3e, %ld words left in streams, %s\n", dir.c_str(), n, nv,
         flags, worst, left, fails || left ? "FAIL" : "pass");
  return fails + (left != 0);
}

// --dump: an m³ sub-box at (off, off, off) of a vector set, as the engine's HBM regions (one 512-bit word a line in
// hex, lane 7 first), the C model's results for it (exp_ka/kb/kc.hex), and the scalars (params.txt), for the
// system simulation (tools/gen_tb_eng.py).
static void hexw(FILE *f, const w512 &w) {
  for (int c = 7; c >= 0; c--) fprintf(f, "%016llx", (unsigned long long)w.range(64 * c + 63, 64 * c).to_uint64());
  fputc('\n', f);
}
static int dump(const std::string &dir, const std::string &out, int m, int off) {
  auto M = meta(dir + "/meta.txt");
  const int n = (int)M["n"], nv = (int)M["nv"], flags = (int)M["flags"];
  const long N = (long)n * n * n, Ns = (long)m * m * m;
  const auto u = load(dir + "/u.f64"), map = load(dir + "/map.f64"), mat = load(dir + "/mat.f64"),
             mouths = load(dir + "/mouths.f64"), ramps = load(dir + "/ramps.f64");
  std::vector<w512> fa(Ns), fb(Ns), fc(Ns), gz((3 * m + 1) / 2 + 2 * Ns), gh(Ns), mw(2 * Ns);
  for (int a = 0; a < 3; a++)
    for (int i = 0; i < m; i++) {
      const int e = a * m + i, src = a * n + off + i;
      w512 &w = gz[e >> 1];
      for (int c = 0; c < 4; c++) { unsigned long long b; memcpy(&b, &map[4 * src + c], 8); w.range(64 * ((e & 1) * 4 + c) + 63, 64 * ((e & 1) * 4 + c)) = b; }
    }
  const long base = (3 * m + 1) / 2;
  for (int kk = 0; kk < m; kk++)
    for (int j = 0; j < m; j++)
      for (int i = 0; i < m; i++) {
        const long p = ((long)kk * m + j) * m + i, q = ((long)(kk + off) * n + j + off) * n + i + off;
        double f[NW];
        for (int w = 0; w < NW; w++) f[w] = wslot_e(w) < nv ? u[(long)wslot_e(w) * N + q] : 0.0;
        fa[p] = word(f, 8); fb[p] = word(f + 8, 8); fc[p] = word(f + 16, NW - 16);
        const double X[3] = {map[4 * (i + off)], map[4 * (n + j + off)], map[4 * (2 * n + kk + off)]};
        const Gauge G = gauge_node(X, mouths.data(), ramps.data(), M["sigma"], M["sigmain"], M["eta"], flags);
        double g[24] = {0};
        g[0] = G.sigma; g[1] = G.gw; g[2] = G.gOm; g[9] = G.K0;
        for (int a = 0; a < 3; a++) { g[3 + a] = G.gs[a]; g[6 + a] = G.gv[a]; g[10 + a] = G.Gt0[a]; g[13 + a] = G.be0[a]; g[16 + a] = G.tc[a]; }
        for (int c = 0; c < 2; c++) gz[base + 2 * p + c] = word(g + 8 * c, 8);
        gh[p] = word(g + 16, 8);
        double x[16] = {0};
        if ((flags & F_HYDRO) && (long)mat.size() >= 10 * N)
          for (int c = 0; c < 10; c++) x[c] = mat[c * N + q];
        mw[2 * p] = word(x, 8); mw[2 * p + 1] = word(x + 8, 8);
      }
  hls::stream<double> in[NW], outs[NW], btap[3], hout;
  hls::stream<Gauge> gin; hls::stream<MapE> min; hls::stream<Mat> mtin;
  hls::stream<Lines> ln[NW]; hls::stream<NodeIn> nin[NW]; hls::stream<Deriv> dv[NW]; hls::stream<NodeC> cin;
  eng_rd(fa.data(), fb.data(), fc.data(), gz.data(), gh.data(), mw.data(), in, gin, min, mtin, m, nv, flags);
  const int n_ = m;
  { const int n = n_; WFIELDS(TWIN) eng_node(btap, gin, min, nin, cin, n); WFIELDS(TUNIT) }
  const Params P{M["sigma"], M["sigmain"], M["eta"], M["chifloor"]};
  combine(dv, cin, mtin, outs, hout, m, flags, P);
  std::vector<w512> ka(Ns), kb(Ns), kc(Ns);
  eng_wr(outs, hout, ka.data(), kb.data(), kc.data(), m);
  auto wr = [&](const char *name, const std::vector<w512> &v) {
    FILE *f = fopen((out + "/" + name).c_str(), "w");
    for (auto &w : v) hexw(f, w);
    fclose(f);
  };
  wr("fa.hex", fa); wr("fb.hex", fb); wr("fc.hex", fc); wr("gz.hex", gz); wr("gh.hex", gh); wr("mat.hex", mw);
  wr("exp_ka.hex", ka); wr("exp_kb.hex", kb); wr("exp_kc.hex", kc);
  FILE *f = fopen((out + "/params.txt").c_str(), "w");
  auto bits = [](double d) { unsigned long long b; memcpy(&b, &d, 8); return b; };
  fprintf(f, "n %d\nnv %d\nflags %d\nsigma %llu\nsigmain %llu\neta %llu\nchiFloor %llu\nwords %ld %ld %ld\n", m, nv, flags,
          bits(M["sigma"]), bits(M["sigmain"]), bits(M["eta"]), bits(M["chifloor"]), Ns, (long)gz.size(), (long)mw.size());
  fclose(f);
  printf("dump: %s, %d^3 at %d (nv %d, flags %d) -> %s\n", dir.c_str(), m, off, nv, flags, out.c_str());
  return 0;
}

int main(int argc, char **argv) {
  if (argc == 6 && std::string(argv[1]) == "--dump") return dump(argv[2], argv[3], atoi(argv[4]), atoi(argv[5]));
  int fails = 0;
  for (int a = 1; a < argc; a++) fails += check(argv[a]);
  return fails != 0;
}
