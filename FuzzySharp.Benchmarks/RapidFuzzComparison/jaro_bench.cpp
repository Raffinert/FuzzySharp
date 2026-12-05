// Jaro / Jaro-Winkler in RapidFuzz C++ on the pairs of JaroBenchmarks (see README).
// Build: g++ -O3 -march=native -std=c++17 -I <rapidfuzz-cpp> jaro_bench.cpp -o jaro_bench
// Run:   jaro_bench <dir with jaro_pairs_*.txt>
#include <rapidfuzz/distance.hpp>
#include <chrono>
#include <cstdio>
#include <fstream>
#include <string>
#include <vector>
#include <algorithm>
using namespace std;
template <class F> double timeit(F f, int ops, double& sink) {
    // median of 15 runs, each repeated to take >= ~300 ms
    int reps = 1; 
    for (;;) { auto t0 = chrono::steady_clock::now(); for (int r = 0; r < reps; r++) sink += f();
        double s = chrono::duration<double>(chrono::steady_clock::now() - t0).count(); if (s > 0.3) break; reps *= 2; }
    vector<double> v;
    for (int k = 0; k < 15; k++) { auto t0 = chrono::steady_clock::now(); for (int r = 0; r < reps; r++) sink += f();
        v.push_back(chrono::duration<double>(chrono::steady_clock::now() - t0).count() / reps / ops); }
    sort(v.begin(), v.end()); return v[v.size() / 2];
}
int main(int argc, char** argv) {
    string dir = argc > 1 ? argv[1] : ".";
    double sink = 0;
    for (int len : {100, 1000, 10000}) {
        ifstream in(dir + "/jaro_pairs_" + to_string(len) + ".txt");
        vector<string> a, b; string x, y;
        while (getline(in, x) && getline(in, y)) { a.push_back(x); b.push_back(y); }
        int n = a.size();
        double sj = 0, sw = 0;
        for (int i = 0; i < n; i++) { sj += rapidfuzz::jaro_similarity(a[i], b[i]); sw += rapidfuzz::jaro_winkler_similarity(a[i], b[i]); }
        double tj = timeit([&] { double s = 0; for (int i = 0; i < n; i++) s += rapidfuzz::jaro_similarity(a[i], b[i]); return s; }, n, sink);
        double tw = timeit([&] { double s = 0; for (int i = 0; i < n; i++) s += rapidfuzz::jaro_winkler_similarity(a[i], b[i]); return s; }, n, sink);
        // cached: scorer built per pair (a is the query), like a one-off cached call
        double tc = timeit([&] { double s = 0; for (int i = 0; i < n; i++) { rapidfuzz::CachedJaro<char> c(a[i]); s += c.similarity(b[i]); } return s; }, n, sink);
        printf("%d jaroSum=%.17g jwSum=%.17g jaro=%.1f ns jw=%.1f ns cachedJaroBuiltPerPair=%.1f ns\n", len, sj, sw, tj * 1e9, tw * 1e9, tc * 1e9);
    }
    fprintf(stderr, "%g\n", sink);
}
