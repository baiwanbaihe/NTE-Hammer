#define NOMINMAX
#include <windows.h>
#include <stdint.h>
#include <string.h>
#include <math.h>
#include <cfenv>
#include <algorithm>
#include <vector>
#include <unordered_map>
#include <unordered_set>
#include <mutex>

#include "generated_vault.h"

namespace {

static const int64_t kMaxBid = 999999999LL;
static const int64_t kHighValueEstimate = 10000000LL;
static const int64_t kHighValueOpeningBid = 5000000LL;
static const int64_t kHighValueBidUnit = 10000LL;
static const int kBlindFinalBidPercent = 60;
static const int kHighValueCapPercent = 75;

static inline uint32_t rotl32(uint32_t v, int c) {
    return (v << c) | (v >> (32 - c));
}

static inline uint32_t load_le32(const uint8_t* p) {
    return static_cast<uint32_t>(p[0])
        | (static_cast<uint32_t>(p[1]) << 8)
        | (static_cast<uint32_t>(p[2]) << 16)
        | (static_cast<uint32_t>(p[3]) << 24);
}

static inline void store_le32(uint8_t* p, uint32_t v) {
    p[0] = static_cast<uint8_t>(v & 0xFF);
    p[1] = static_cast<uint8_t>((v >> 8) & 0xFF);
    p[2] = static_cast<uint8_t>((v >> 16) & 0xFF);
    p[3] = static_cast<uint8_t>((v >> 24) & 0xFF);
}

static void chacha20_block(const uint8_t key[32], uint32_t counter, const uint8_t nonce[12], uint8_t out[64]) {
    uint32_t state[16] = {
        0x61707865u, 0x3320646eu, 0x79622d32u, 0x6b206574u,
        load_le32(key + 0), load_le32(key + 4), load_le32(key + 8), load_le32(key + 12),
        load_le32(key + 16), load_le32(key + 20), load_le32(key + 24), load_le32(key + 28),
        counter,
        load_le32(nonce + 0), load_le32(nonce + 4), load_le32(nonce + 8)
    };
    uint32_t w[16];
    memcpy(w, state, sizeof(w));

    auto qr = [&](int a, int b, int c, int d) {
        w[a] += w[b]; w[d] = rotl32(w[d] ^ w[a], 16);
        w[c] += w[d]; w[b] = rotl32(w[b] ^ w[c], 12);
        w[a] += w[b]; w[d] = rotl32(w[d] ^ w[a], 8);
        w[c] += w[d]; w[b] = rotl32(w[b] ^ w[c], 7);
    };

    for (int i = 0; i < 10; ++i) {
        qr(0, 4, 8, 12); qr(1, 5, 9, 13); qr(2, 6, 10, 14); qr(3, 7, 11, 15);
        qr(0, 5, 10, 15); qr(1, 6, 11, 12); qr(2, 7, 8, 13); qr(3, 4, 9, 14);
    }
    for (int i = 0; i < 16; ++i) {
        store_le32(out + i * 4, w[i] + state[i]);
    }
}

static void chacha20_xor(const uint8_t key[32], const uint8_t nonce[12], const uint8_t* in, size_t len, uint8_t* out) {
    uint8_t ks[64];
    uint32_t blk = 1;
    size_t pos = 0;
    while (pos < len) {
        chacha20_block(key, blk++, nonce, ks);
        size_t chunk = (len - pos) < 64 ? (len - pos) : 64;
        for (size_t i = 0; i < chunk; ++i) out[pos + i] = in[pos + i] ^ ks[i];
        pos += chunk;
    }
    SecureZeroMemory(ks, sizeof(ks));
}

static void derive_vault_key(uint8_t key[32]) {
    for (int i = 0; i < 32; ++i) {
        key[i] = static_cast<uint8_t>(VAULT_SHARE_A[i] ^ VAULT_SHARE_B[i] ^ ((i * 37 + 0x5A) & 0xFF));
    }
}

static inline int64_t round_even_i64(double v) {
    return static_cast<int64_t>(std::nearbyint(v));
}

static inline double round_even_dec(double v, double scale) {
    return std::nearbyint(v * scale) / scale;
}

static inline double clamp_sym(double v, double limit) {
    return v < -limit ? -limit : (v > limit ? limit : v);
}

static inline bool log_amount(bool has, int64_t val, double& out) {
    if (!has) return false;
    out = std::log(1.0 + static_cast<double>(val) / 100000.0);
    return true;
}

static inline double gap_opt(bool ha, double a, bool hb, double b, double missing) {
    if (!ha || !hb) return (ha || hb) ? missing : 0.0;
    return std::fabs(a - b);
}

static inline int early_multiplier(int round) {
    switch (round) {
        case 1: return 20;
        case 2: return 16;
        case 3: return 13;
        case 4: return 11;
        default: return 0;
    }
}

static inline int64_t close_threshold(int64_t rival, int multiplier) {
    return rival * multiplier / 10 + 1;
}

static inline int64_t high_value_cap(int64_t estimate) {
    int64_t capped = estimate * kHighValueCapPercent / 100;
    if (capped > kMaxBid) capped = kMaxBid;
    return (capped / kHighValueBidUnit) * kHighValueBidUnit;
}

static inline int64_t high_value_block_target(int64_t estimate, int multiplier) {
    return (estimate * 10 + multiplier - 1) / multiplier;
}

static inline int64_t round_up_unit(int64_t amount) {
    return ((amount + kHighValueBidUnit - 1) / kHighValueBidUnit) * kHighValueBidUnit;
}

struct Features {
    bool has_estimate = false;
    double estimate = 0.0;
    bool has_estimate_change = false;
    double estimate_change = 0.0;
    bool has_rival = false;
    double rival = 0.0;
    bool has_rival_change = false;
    double rival_change = 0.0;
    bool has_own = false;
    double own = 0.0;
    bool has_rank = false;
    int rank = 0;
    uint8_t tier = 0;          // 0=null, 1=low, 2=mid, 3=high
    uint8_t market_period = 0; // 0=null, 1=night, 2=day
};

struct Example {
    uint16_t mask = 0;
    uint8_t number = 0;
    uint8_t tier = 0;
    uint8_t market_period = 0;
    int8_t instrument_used = -1; // -1=null, 0=false, 1=true
    int16_t previous_rank = 0;
    int64_t estimate = 0;
    int64_t previous_rival = 0;
    int64_t earlier_rival = 0;
    int64_t previous_own = 0;
    int64_t previous_estimate = 0;
    int64_t rival = 0;
    int64_t value = 0;
    int64_t rival_second = 0;
    int64_t next_close_price = 0;
    double sample_weight = 1.0;

    bool has_prev_rival() const { return (mask & (1u << 0)) != 0; }
    bool has_earlier_rival() const { return (mask & (1u << 1)) != 0; }
    bool has_prev_own() const { return (mask & (1u << 2)) != 0; }
    bool has_prev_estimate() const { return (mask & (1u << 3)) != 0; }
    bool has_prev_rank() const { return (mask & (1u << 4)) != 0; }
    bool has_rival_second() const { return (mask & (1u << 5)) != 0; }
    bool has_next_close() const { return (mask & (1u << 6)) != 0; }
};

struct CandidateExample {
    Example ex;
    Features feat;
};

struct Scenario {
    int64_t rival = 0;
    int64_t value = 0;
    int64_t second = 0;
    double weight = 0.0;
    double carry = 0.0;
    bool has_next_price = false;
    int64_t next_price = 0;
    bool counter = false;
};

struct Offer {
    int64_t price = 0;
    double score = 0.0;
    double win = 0.0;
    double loss = 0.0;
    double margin = 0.0;
    double win_squared_weights = 0.0;
    double rival_win = 0.0;
    double continues = 0.0;
    double now = 0.0;
    double later = 0.0;
};

// Action enum: 0=none, 1=bid, 2=withdraw, 3=insufficient
// Reason enum: 0=none, 1=suspected_rival_budget, 2=high_value_budget_limit, 3=confirmed_high_estimate,
//              4=protect_third_round, 5=no_confirmed_estimate, 6=low_effective_examples
// Stance enum: 0=none, 1=high_value_budget_edge, 2=high_value_block, 3=high_value_final,
//              4=round_two_guard, 5=pattern_hold, 6=pattern_final, 7=contest, 8=buy_cheap,
//              9=early_close, 10=continue
// Direction enum: 0=none, 1=lower, 2=higher, 3=same
struct NativeBidInput {
    uint32_t mask;
    // mask bits:
    // 0: estimate, 1: previous_rival, 2: earlier_rival, 3: previous_own, 4: previous_estimate,
    // 5: previous_rank, 6: patterned_rival_forecast, 7: rival_budget_candidate, 8: rival_budget_previous
    int32_t number;
    int32_t previous_rank;
    int32_t tier;            // 0=null, 1=low, 2=mid, 3=high
    int32_t market_period;   // 0=null, 1=night, 2=day
    int32_t instrument_used; // -1=null, 0=false, 1=true
    int64_t estimate;
    int64_t previous_rival;
    int64_t earlier_rival;
    int64_t previous_own;
    int64_t previous_estimate;
    int64_t patterned_rival_forecast;
    int64_t rival_budget_candidate;
    int64_t rival_budget_previous;
};

struct NativeBidOutput {
    uint32_t mask;
    // mask bits:
    // 0: price, 1: value_p25, 2: value_p50, 3: value_mean, 4: model_bid_ceiling,
    // 5: effective_examples, 6: estimated_win, 7: estimated_loss, 8: round_multiplier,
    // 9: estimated_counter_attempt, 10: estimated_rival_close, 11: estimated_continue,
    // 12: previous_close_target, 13: patterned_rival_forecast, 14: blocked_rival_ceiling, 15: round_two_floor
    int32_t action;
    int32_t reason;
    int32_t stance;
    int32_t direction;
    int64_t price;
    int64_t value_p25;
    int64_t value_p50;
    int64_t value_mean;
    int64_t model_bid_ceiling;
    double effective_examples;
    double estimated_win;
    double estimated_loss;
    double round_multiplier;
    double estimated_counter_attempt;
    double estimated_rival_close;
    double estimated_continue;
    int64_t previous_close_target;
    int64_t patterned_rival_forecast;
    int64_t blocked_rival_ceiling;
    int64_t round_two_floor;
};

static inline bool in_has(const NativeBidInput& x, int bit) { return (x.mask & (1u << bit)) != 0; }

static inline int32_t bid_direction(int64_t price, const NativeBidInput& in) {
    if (!in_has(in, 3) || in.previous_own <= 0) return 0;
    if (price < in.previous_own) return 1;
    if (price > in.previous_own) return 2;
    return 3;
}

static inline int64_t previous_leader_ex(const Example& y) {
    if (!y.has_prev_rival()) return 0;
    int64_t own = y.has_prev_own() ? y.previous_own : 0;
    return own > y.previous_rival ? own : y.previous_rival;
}

static inline int64_t previous_leader_in(const NativeBidInput& x) {
    if (!in_has(x, 1)) return 0;
    int64_t own = in_has(x, 3) ? x.previous_own : 0;
    return own > x.previous_rival ? own : x.previous_rival;
}

static Features make_features_ex(const Example& e, bool market_aware) {
    Features f;
    f.has_estimate = log_amount(true, e.estimate, f.estimate);
    if (!market_aware || e.number == 3 || e.instrument_used == 1) {
        double prev_est = 0.0;
        if (f.has_estimate && log_amount(e.has_prev_estimate(), e.previous_estimate, prev_est)) {
            f.has_estimate_change = true;
            f.estimate_change = f.estimate - prev_est;
        }
    }
    f.market_period = market_aware ? e.market_period : 0;
    f.has_rival = log_amount(e.has_prev_rival(), e.previous_rival, f.rival);
    double earlier = 0.0;
    if (f.has_rival && log_amount(e.has_earlier_rival(), e.earlier_rival, earlier)) {
        f.has_rival_change = true;
        f.rival_change = f.rival - earlier;
    }
    f.has_own = log_amount(e.has_prev_own(), e.previous_own, f.own);
    f.has_rank = e.has_prev_rank();
    f.rank = e.previous_rank;
    f.tier = e.tier;
    return f;
}

static Features make_features_in(const NativeBidInput& x, bool market_aware) {
    Features f;
    f.has_estimate = log_amount(in_has(x, 0), x.estimate, f.estimate);
    if (!market_aware || x.number == 3 || x.instrument_used == 1) {
        double prev_est = 0.0;
        if (f.has_estimate && log_amount(in_has(x, 4), x.previous_estimate, prev_est)) {
            f.has_estimate_change = true;
            f.estimate_change = f.estimate - prev_est;
        }
    }
    f.market_period = market_aware ? static_cast<uint8_t>(x.market_period) : 0;
    f.has_rival = log_amount(in_has(x, 1), x.previous_rival, f.rival);
    double earlier = 0.0;
    if (f.has_rival && log_amount(in_has(x, 2), x.earlier_rival, earlier)) {
        f.has_rival_change = true;
        f.rival_change = f.rival - earlier;
    }
    f.has_own = log_amount(in_has(x, 3), x.previous_own, f.own);
    f.has_rank = in_has(x, 5);
    f.rank = x.previous_rank;
    f.tier = static_cast<uint8_t>(x.tier);
    return f;
}

static double calc_distance(const Features& x, const Features& y, int multiplier) {
    double rank = 0.0;
    if (x.has_rank == y.has_rank && (!x.has_rank || x.rank == y.rank)) {
        rank = 0.0;
    } else if (!x.has_rank || !y.has_rank) {
        rank = 0.95;
    } else {
        rank = 0.45 * std::fabs(static_cast<double>(x.rank - y.rank));
    }
    double weight = 2.2 * std::fabs(x.estimate - y.estimate)
        + 0.6 * gap_opt(x.has_estimate_change, x.estimate_change, y.has_estimate_change, y.estimate_change, 0.2)
        + 1.5 * gap_opt(x.has_rival, x.rival, y.has_rival, y.rival, 0.72)
        + 0.85 * gap_opt(x.has_rival_change, x.rival_change, y.has_rival_change, y.rival_change, 0.23)
        + rank;
    if (x.has_rank) weight += 0.45 * gap_opt(x.has_own, x.own, y.has_own, y.own, 0.2);
    if (multiplier > 0 && !x.has_rank && x.has_rival) weight += 0.35 * gap_opt(x.has_own, x.own, y.has_own, y.own, 0.2);
    if (x.tier != 0 && y.tier != 0 && x.tier != y.tier) weight += 0.15;
    if (x.market_period != 0 && x.market_period != y.market_period) weight += 2.5;
    return weight;
}

static Scenario project_example(const NativeBidInput& x, const Example& y, double distance, int multiplier) {
    double value_factor = std::exp(0.5 * clamp_sym(std::log(static_cast<double>(x.estimate) / static_cast<double>(y.estimate)), 0.8));
    double price_factor = 1.0;
    if (in_has(x, 1) && y.has_prev_rival()) {
        price_factor = std::exp(0.55 * clamp_sym(std::log((static_cast<double>(x.previous_rival) + 100000.0) / (static_cast<double>(y.previous_rival) + 100000.0)), 0.9));
    } else if (in_has(x, 5) && y.has_prev_rank() && (in_has(x, 3) && x.previous_own > 0) && (y.has_prev_own() && y.previous_own > 0)) {
        price_factor = std::exp(0.35 * clamp_sym(std::log((static_cast<double>(x.previous_own) + 100000.0) / (static_cast<double>(y.previous_own) + 100000.0)), 0.75));
    }
    Scenario result;
    result.rival = round_even_i64(static_cast<double>(y.rival) * price_factor);
    result.value = round_even_i64(static_cast<double>(y.value) * value_factor);
    result.weight = std::exp(-distance) * y.sample_weight;
    if (multiplier > 0) {
        int64_t historic_leader = previous_leader_ex(y);
        int64_t live_leader = previous_leader_in(x);
        if (historic_leader > 0 && y.rival >= close_threshold(historic_leader, multiplier)) {
            result.counter = true;
            if (live_leader > 0) {
                int64_t target = close_threshold(live_leader, multiplier);
                int64_t historic_target = close_threshold(historic_leader, multiplier);
                double frac = static_cast<double>(y.rival - historic_target) / static_cast<double>(historic_target);
                if (frac > 0.25) frac = 0.25;
                int64_t boosted = target + round_even_i64(static_cast<double>(target) * frac);
                if (boosted > kMaxBid) boosted = kMaxBid;
                if (boosted > result.rival) result.rival = boosted;
            }
        }
        int64_t sec = round_even_i64(static_cast<double>(y.rival_second) * price_factor);
        result.second = sec < result.rival ? sec : result.rival;
        if (y.has_next_close()) {
            result.has_next_price = true;
            result.next_price = round_even_i64(static_cast<double>(y.next_close_price) * price_factor);
        }
    }
    return result;
}

static int64_t percentile_val(const std::vector<Scenario>& values, double target) {
    for (const auto& row : values) {
        target -= row.weight;
        if (target <= 0.0) return row.value;
    }
    return values.back().value;
}

struct ModelEngine {
    bool ready = false;
    char model_id[20] = {0};
    char policy_name[32] = {0};
    char trained_before[20] = {0};
    double penalty = 1.0;
    double cap_fraction = 1.0;
    bool round_aware = false;
    bool market_aware = false;
    bool round_two_guard = false;
    std::unordered_map<int, std::vector<CandidateExample>> by_round;
    std::unordered_map<int, std::vector<int64_t>> style_steps;
    std::unordered_map<int, std::vector<int64_t>> style_motifs;
    std::unordered_map<int, std::vector<int64_t>> style_tail_edits;
    std::unordered_set<int64_t> familiar_tails;

    bool load_binary(const uint8_t* data, size_t len) {
        size_t pos = 0;
        auto need = [&](size_t n) { return pos + n <= len; };
        auto rd = [&](void* dst, size_t n) -> bool {
            if (!need(n)) return false;
            memcpy(dst, data + pos, n);
            pos += n;
            return true;
        };

        char magic[4];
        uint8_t ver, policy_id, flags, reserved;
        if (!rd(magic, 4) || memcmp(magic, "HMC2", 4) != 0) return false;
        if (!rd(&ver, 1) || ver != 2) return false;
        if (!rd(&policy_id, 1) || !rd(&flags, 1) || !rd(&reserved, 1)) return false;

        char id16[16], tb16[16];
        if (!rd(id16, 16) || !rd(tb16, 16)) return false;
        memset(model_id, 0, sizeof(model_id));
        memcpy(model_id, id16, 16);
        memset(trained_before, 0, sizeof(trained_before));
        memcpy(trained_before, tb16, 16);

        round_aware = (flags & 1) != 0;
        market_aware = (flags & 2) != 0;
        round_two_guard = (flags & 4) != 0;

        if (policy_id == 0) {
            strcpy_s(policy_name, "balanced"); penalty = 1.0; cap_fraction = 1.0;
        } else if (policy_id == 1) {
            strcpy_s(policy_name, "loss_averse"); penalty = 2.0; cap_fraction = 0.7;
        } else if (policy_id == 2) {
            strcpy_s(policy_name, "capital_preserving"); penalty = 3.5; cap_fraction = 0.5;
        } else {
            return false;
        }

        uint32_t count = 0;
        if (!rd(&count, 4) || count == 0 || count > 200000) return false;

        by_round.clear();
        for (uint32_t i = 0; i < count; ++i) {
            Example e;
            int32_t pad = 0;
            if (!rd(&e.mask, 2) || !rd(&e.number, 1) || !rd(&e.tier, 1) || !rd(&e.market_period, 1)
                || !rd(&e.instrument_used, 1) || !rd(&e.previous_rank, 2) || !rd(&pad, 4)
                || !rd(&e.estimate, 8) || !rd(&e.previous_rival, 8) || !rd(&e.earlier_rival, 8)
                || !rd(&e.previous_own, 8) || !rd(&e.previous_estimate, 8) || !rd(&e.rival, 8)
                || !rd(&e.value, 8) || !rd(&e.rival_second, 8) || !rd(&e.next_close_price, 8)
                || !rd(&e.sample_weight, 8)) {
                return false;
            }
            CandidateExample ce;
            ce.ex = e;
            ce.feat = make_features_ex(e, market_aware);
            by_round[e.number].push_back(ce);
        }

        auto read_dict = [&](std::unordered_map<int, std::vector<int64_t>>& dst) -> bool {
            dst.clear();
            uint32_t nkeys = 0;
            if (!rd(&nkeys, 4) || nkeys > 64) return false;
            for (uint32_t i = 0; i < nkeys; ++i) {
                uint32_t rnum = 0, nvals = 0;
                if (!rd(&rnum, 4) || !rd(&nvals, 4) || nvals > 100000) return false;
                std::vector<int64_t> vec(nvals);
                if (nvals > 0 && !rd(vec.data(), nvals * sizeof(int64_t))) return false;
                dst[static_cast<int>(rnum)] = std::move(vec);
            }
            return true;
        };

        if (!read_dict(style_steps) || !read_dict(style_motifs) || !read_dict(style_tail_edits)) return false;

        familiar_tails.clear();
        for (const auto& kv : style_tail_edits) {
            for (int64_t t : kv.second) familiar_tails.insert(t);
        }
        ready = true;
        return true;
    }

    bool looks_like_budget_quote(int64_t amount) const {
        int64_t tail = amount % 10000;
        if (tail % 100 == 0 || tail < 10 || tail > 9990 || tail % 1000 == 520 || tail == 1314 || familiar_tails.count(tail))
            return false;
        int d0 = static_cast<int>((tail / 1000) % 10);
        int d1 = static_cast<int>((tail / 100) % 10);
        int d2 = static_cast<int>((tail / 10) % 10);
        int d3 = static_cast<int>(tail % 10);
        int step = d1 - d0;
        bool consecutive = (step == 1 || step == -1) && (d2 - d1 == step) && (d3 - d2 == step);
        int seen = (1 << d0) | (1 << d1) | (1 << d2) | (1 << d3);
        int distinct = 0;
        for (int b = 0; b < 10; ++b) if (seen & (1 << b)) ++distinct;
        return distinct >= 3 && !consecutive;
    }

    std::vector<int64_t> candidate_prices(
        const NativeBidInput& input,
        const std::vector<Scenario>& samples,
        int64_t cap,
        int round_num,
        const std::vector<int64_t>& steps,
        const std::unordered_set<int64_t>& motifs,
        int multiplier = 0) const {

        auto edit_it = style_tail_edits.find(round_num);
        bool edited = (edit_it != style_tail_edits.end());
        const std::vector<int64_t>* edits = edited ? &edit_it->second : nullptr;

        std::unordered_set<int64_t> anchors;
        anchors.reserve(samples.size() * 3 + 8);
        for (const auto& s : samples) {
            if (s.rival >= 0 && s.rival < cap) anchors.insert(s.rival);
        }
        if (multiplier > 0) {
            for (const auto& s : samples) {
                int64_t a1 = close_threshold(s.rival, multiplier) - 1;
                if (a1 < cap) anchors.insert(a1);
                int64_t a2 = (s.rival * 10 + multiplier - 1) / multiplier - 1;
                if (a2 < 0) a2 = 0;
                if (a2 < cap) anchors.insert(a2);
            }
            if (in_has(input, 1)) {
                int64_t a3 = close_threshold(input.previous_rival, multiplier) - 1;
                if (a3 < cap) anchors.insert(a3);
            }
        }
        if (edited && in_has(input, 1) && input.previous_rival >= 0 && input.previous_rival < cap) {
            anchors.insert(input.previous_rival);
        }

        std::vector<int64_t> grids;
        if (edited) {
            for (int64_t st : steps) if (st > 10000) grids.push_back(st);
            grids.push_back(10000);
        } else {
            grids = steps;
        }

        std::unordered_set<int64_t> candidates = motifs;
        candidates.reserve(anchors.size() * (grids.size() + (edits ? edits->size() : 0)) + motifs.size() + 8);
        for (int64_t anchor : anchors) {
            for (int64_t step : grids) {
                candidates.insert((anchor / step + 1) * step);
            }
            if (round_num == 5) {
                int64_t tick = anchor + 1;
                if (edited && tick % 1000 == 0 && tick % 10000 != 0) ++tick;
                candidates.insert(tick);
            }
            if (!edited) continue;
            int64_t basis = (anchor / 10000) * 10000;
            for (int64_t tail : *edits) {
                int64_t price = basis + tail;
                candidates.insert(price <= anchor ? price + 10000 : price);
            }
        }

        int64_t prior = in_has(input, 3) ? input.previous_own : 0;
        if (prior > 0) {
            bool keep = motifs.count(prior) > 0;
            if (!keep) {
                for (int64_t st : grids) if (prior % st == 0) { keep = true; break; }
            }
            if (!keep && edited) {
                int64_t ptail = prior % 10000;
                for (int64_t t : *edits) if (t == ptail) { keep = true; break; }
            }
            if (keep) candidates.insert(prior);
        }

        std::vector<int64_t> sorted;
        sorted.reserve(candidates.size());
        for (int64_t p : candidates) {
            if (p > 0 && p <= cap && (!edited || p % 1000 != 0 || p % 10000 == 0)) {
                sorted.push_back(p);
            }
        }
        std::sort(sorted.begin(), sorted.end());
        return sorted;
    }

    bool pattern_bid(
        const NativeBidInput& input,
        int64_t cap,
        int64_t middle,
        int round_num,
        const std::vector<int64_t>& steps,
        const std::unordered_set<int64_t>& motifs,
        int multiplier,
        int64_t& out_price) const {

        int64_t forecast = in_has(input, 6) ? input.patterned_rival_forecast : 0;
        if (!round_aware || forecast <= 0 || (input.number != 4 && input.number != 5)) return false;
        int64_t target = 0;
        int64_t ceiling = cap;
        if (multiplier > 0) {
            if (forecast >= middle) return false;
            target = (forecast * 10 + multiplier - 1) / multiplier;
            int64_t c = close_threshold(forecast, multiplier) - 1;
            ceiling = c < cap ? c : cap;
        } else {
            target = forecast + 1;
        }
        NativeBidInput synthetic = {};
        synthetic.mask = (1u << 1);
        synthetic.previous_rival = target - 1;
        std::vector<Scenario> one(1);
        one[0].rival = target - 1;
        auto cands = candidate_prices(synthetic, one, ceiling, round_num, steps, motifs, 0);
        for (int64_t p : cands) {
            if (p >= target) { out_price = p; return true; }
        }
        return false;
    }

    Offer score_price(
        int64_t price,
        const std::vector<Scenario>& samples,
        int multiplier,
        const std::unordered_set<int64_t>& motifs,
        int64_t preferred_step,
        double precision_cost) const {

        Offer offer;
        offer.price = price;
        for (const auto& s : samples) {
            if (multiplier > 0) {
                if (price < close_threshold(s.rival, multiplier)) {
                    int64_t mx = price > s.second ? price : s.second;
                    if (s.rival >= close_threshold(mx, multiplier)) offer.rival_win += s.weight;
                    else { offer.continues += s.weight; offer.later += s.weight * s.carry; }
                    continue;
                }
            } else if (price <= s.rival) {
                continue;
            }
            int64_t gain = s.value - price;
            offer.win += s.weight;
            offer.margin += s.weight * gain;
            offer.win_squared_weights += s.weight * s.weight;
            if (gain < 0) offer.loss += s.weight;
            int64_t neg = gain < 0 ? -gain : 0;
            offer.now += s.weight * (static_cast<double>(gain) - penalty * static_cast<double>(neg));
        }
        offer.score = offer.now + offer.later;
        if (!motifs.count(price) && price % preferred_step != 0) offer.score -= precision_cost;
        return offer;
    }

    NativeBidOutput decide_high_value(const NativeBidInput& input, int multiplier) const {
        int64_t estimate = input.estimate;
        int64_t cap = high_value_cap(estimate);
        int64_t prev_rival = in_has(input, 1) ? input.previous_rival : 0;
        int64_t target = 0;
        if (input.number == 1) {
            target = kHighValueOpeningBid;
        } else if (multiplier > 0) {
            target = high_value_block_target(estimate, multiplier);
        } else {
            int64_t earlier_rival = in_has(input, 2) ? input.earlier_rival : 0;
            int64_t prev_own = in_has(input, 3) ? input.previous_own : 0;
            bool was_behind = in_has(input, 5) && input.previous_rank > 1;
            int64_t rival_floor = prev_rival > 0 ? prev_rival : (earlier_rival > (was_behind ? prev_own : 0) ? earlier_rival : (was_behind ? prev_own : 0));
            int64_t pf = in_has(input, 6) ? input.patterned_rival_forecast : 0;
            int64_t projected_rival = rival_floor > pf ? rival_floor : pf;
            if (earlier_rival > 0 && prev_rival > earlier_rival) {
                int64_t trend = prev_rival + (prev_rival - earlier_rival);
                if (trend > projected_rival) projected_rival = trend;
            }
            int64_t fallback = prev_rival > 0 ? 0 : (estimate * kBlindFinalBidPercent + 99) / 100;
            target = fallback > (projected_rival + 1) ? fallback : (projected_rival + 1);
        }
        int64_t rounded = round_up_unit(target);
        int64_t price = rounded < cap ? rounded : cap;
        int64_t budget = in_has(input, 7) ? input.rival_budget_candidate : 0;
        int64_t prev_budget = in_has(input, 8) ? input.rival_budget_previous : 0;
        int64_t premium = round_up_unit(budget + 1);
        bool budget_limited = input.number >= 3 && budget > 0 && in_has(input, 8) && budget == prev_rival && premium <= price
            && looks_like_budget_quote(budget) && (prev_budget == budget || !looks_like_budget_quote(prev_budget));
        if (budget_limited) price = premium;

        NativeBidOutput out = {};
        out.action = 1; // bid
        out.stance = budget_limited ? 1 : (multiplier > 0 ? 2 : 3);
        out.reason = budget_limited ? 1 : (rounded > cap ? 2 : 3);
        out.direction = bid_direction(price, input);
        out.price = price; out.mask |= (1u << 0);
        out.model_bid_ceiling = cap; out.mask |= (1u << 4);
        if (multiplier > 0) {
            out.blocked_rival_ceiling = close_threshold(price, multiplier) - 1;
            out.mask |= (1u << 14);
            out.round_multiplier = static_cast<double>(multiplier) / 10.0;
            out.mask |= (1u << 8);
        } else if (in_has(input, 6)) {
            out.patterned_rival_forecast = input.patterned_rival_forecast;
            out.mask |= (1u << 13);
        }
        return out;
    }

    static int64_t round_two_floor(const NativeBidInput& input, const std::vector<Scenario>& samples, int64_t cap) {
        const int multiplier = 16;
        int64_t base = in_has(input, 1) ? input.previous_rival : (in_has(input, 3) ? input.previous_own : 0);
        int64_t target = high_value_block_target(base, multiplier);
        struct Risk { int64_t price; double weight; };
        std::vector<Risk> risks;
        risks.reserve(samples.size());
        double sum_w = 0.0;
        for (const auto& s : samples) {
            int64_t rp = (s.rival >= close_threshold(s.second, multiplier)) ? high_value_block_target(s.rival, multiplier) : 0;
            risks.push_back({rp, s.weight});
            sum_w += s.weight;
        }
        std::stable_sort(risks.begin(), risks.end(), [](const Risk& a, const Risk& b) {
            if (a.price != b.price) return a.price < b.price;
            return a.weight < b.weight;
        });
        double remaining = sum_w * 0.80;
        for (const auto& r : risks) {
            remaining -= r.weight;
            if (remaining <= 0.0) {
                if (r.price > target) target = r.price;
                break;
            }
        }
        int64_t rounded = round_up_unit(target);
        int64_t cap_unit = ((cap > 0 ? cap : 0) / kHighValueBidUnit) * kHighValueBidUnit;
        return rounded < cap_unit ? rounded : cap_unit;
    }

    static void record_round_two_guard(NativeBidOutput& d, const NativeBidInput& in, int64_t price) {
        d.action = 1; // bid
        d.stance = 4; // round_two_guard
        d.reason = 4; // protect_third_round
        d.price = price; d.mask |= (1u << 0);
        d.round_two_floor = price; d.mask |= (1u << 15);
        d.blocked_rival_ceiling = close_threshold(price, 16) - 1; d.mask |= (1u << 14);
        d.round_multiplier = 1.6; d.mask |= (1u << 8);
        d.direction = bid_direction(price, in);
    }

    NativeBidOutput decide(const NativeBidInput& input, bool force_regular) const {
        NativeBidOutput out = {};
        if (input.number < 1 || input.number > 5) {
            out.action = 3;
            out.reason = 6;
            return out;
        }
        if (!in_has(input, 0) || input.estimate <= 0) {
            out.action = 3; // insufficient
            out.reason = 5; // no_confirmed_estimate
            return out;
        }
        const bool final_round = input.number == 5;
        const bool missing = input.number > 1 && !in_has(input, 1);
        const bool rank_only = missing && in_has(input, 5);
        if (missing && !rank_only) {
            out.action = 3;
            out.reason = 6;
            out.mask |= (1u << 5); // zero effective examples
            return out;
        }
        force_regular = force_regular || rank_only;
        int multiplier = (round_aware && !force_regular) ? early_multiplier(input.number) : 0;
        const bool high = round_aware && !force_regular && input.estimate >= kHighValueEstimate;
        if (high && !final_round) {
            return decide_high_value(input, multiplier);
        }

        Features features = make_features_in(input, market_aware);
        std::vector<const CandidateExample*> compatible;
        auto it = by_round.find(input.number);
        if (it != by_round.end()) {
            compatible.reserve(it->second.size());
            for (const auto& ce : it->second) {
                if (rank_only && (!ce.ex.has_prev_rank() || ce.ex.has_prev_rival())) continue;
                if (multiplier == 0 || ce.ex.has_rival_second()) compatible.push_back(&ce);
            }
        }
        if (features.market_period != 0 && !rank_only) {
            std::vector<const CandidateExample*> same;
            same.reserve(compatible.size());
            for (const auto* ce : compatible) {
                if (ce->feat.market_period == features.market_period) same.push_back(ce);
            }
            if (same.size() >= 32) compatible.swap(same);
        }

        struct Scored { const Example* ex; double dist; };
        std::vector<Scored> scored;
        scored.reserve(compatible.size());
        for (const auto* ce : compatible) {
            scored.push_back({&ce->ex, calc_distance(features, ce->feat, multiplier)});
        }
        std::stable_sort(scored.begin(), scored.end(), [](const Scored& a, const Scored& b) {
            return a.dist < b.dist;
        });
        size_t take = scored.size() < 64 ? scored.size() : 64;
        std::vector<Scenario> samples;
        samples.reserve(take);
        double total = 0.0, sum_sq = 0.0, weighted_distance = 0.0;
        for (size_t i = 0; i < take; ++i) {
            Scenario s = project_example(input, *scored[i].ex, scored[i].dist, multiplier);
            total += s.weight;
            sum_sq += s.weight * s.weight;
            weighted_distance += s.weight * scored[i].dist;
            samples.push_back(s);
        }
        double effective = total == 0.0 ? 0.0 : (total * total / sum_sq);
        bool protect_third = round_two_guard && multiplier == 16;

        // In rank-only mode the entire selected pool is same-mode.
        if (effective < (rank_only ? 6.0 : 10.0) || (rank_only && weighted_distance > 1.5 * total)) {
            if (multiplier == 0) {
                out.action = 3; // insufficient
                out.reason = 6; // low_effective_examples
                out.effective_examples = round_even_dec(effective, 10.0);
                out.mask |= (1u << 5);
                return out;
            }
            NativeBidOutput fb = decide(input, true);
            if (protect_third) {
                int64_t ceiling = (fb.mask & (1u << 1)) ? fb.value_p25 : input.estimate;
                std::vector<Scenario> empty_s;
                int64_t fl = round_two_floor(input, empty_s, ceiling);
                int64_t fb_price = (fb.mask & (1u << 0)) ? fb.price : 0;
                if (fl > fb_price) {
                    record_round_two_guard(fb, input, fl);
                    fb.mask &= ~((1u << 6) | (1u << 7));
                    if (!(fb.mask & (1u << 4))) {
                        fb.model_bid_ceiling = ceiling;
                        fb.mask |= (1u << 4);
                    }
                }
            }
            return fb;
        }

        std::vector<Scenario> values = samples;
        std::stable_sort(values.begin(), values.end(), [](const Scenario& a, const Scenario& b) {
            if (a.value != b.value) return a.value < b.value;
            return a.weight < b.weight;
        });
        int64_t lower = percentile_val(values, total * 0.25);
        int64_t middle = percentile_val(values, total * 0.5);
        int64_t cap_calc = round_even_i64(static_cast<double>(lower) + cap_fraction * static_cast<double>(middle > lower ? (middle - lower) : 0));
        int64_t cap = cap_calc < kMaxBid ? cap_calc : kMaxBid;
        const bool stressed = rank_only || input.estimate >= 5000000 || effective < 32;
        if (rank_only || (final_round && stressed)) cap = std::min(cap, lower * 9 / 10);
        if (final_round) cap = std::min(cap, std::min(lower * 95 / 100, input.estimate * 18 / 10));
        if (high) cap = std::min(cap, high_value_cap(input.estimate));

        std::vector<int64_t> steps;
        auto st_it = style_steps.find(input.number);
        if (st_it != style_steps.end() && !st_it->second.empty()) steps = st_it->second;
        else steps.push_back(1);

        std::unordered_set<int64_t> motifs;
        auto mo_it = style_motifs.find(input.number);
        if (mo_it != style_motifs.end()) {
            for (int64_t m : mo_it->second) motifs.insert(m);
        }

        double weighted_val = 0.0;
        for (const auto& v : values) weighted_val += static_cast<double>(v.value) * v.weight;

        out.action = 2; // withdraw
        out.effective_examples = round_even_dec(effective, 10.0); out.mask |= (1u << 5);
        out.value_p25 = lower; out.mask |= (1u << 1);
        out.value_p50 = middle; out.mask |= (1u << 2);
        out.value_mean = round_even_i64(weighted_val / total); out.mask |= (1u << 3);
        out.model_bid_ceiling = cap; out.mask |= (1u << 4);

        int64_t pat_price = 0;
        if (!force_regular) {
            if (pattern_bid(input, cap, middle, input.number, steps, motifs, multiplier, pat_price) && !final_round) {
                out.action = 1; // bid
                out.price = pat_price; out.mask |= (1u << 0);
                out.stance = multiplier > 0 ? 5 : 6; // pattern_hold / pattern_final
                out.direction = bid_direction(pat_price, input);
                if (multiplier > 0) {
                    out.round_multiplier = static_cast<double>(multiplier) / 10.0;
                    out.mask |= (1u << 8);
                }
                if (in_has(input, 6)) {
                    out.patterned_rival_forecast = input.patterned_rival_forecast;
                    out.mask |= (1u << 13);
                }
                return out;
            }
        }

        auto candidates = candidate_prices(input, samples, cap, input.number, steps, motifs, multiplier);
        NativeBidOutput high_offer = {};
        if (high) high_offer = decide_high_value(input, 0);
        for (int64_t extra : {pat_price, high_offer.price}) {
            if (extra <= 0 || extra > cap) continue;
            auto pos = std::lower_bound(candidates.begin(), candidates.end(), extra);
            if (pos == candidates.end() || *pos != extra) candidates.insert(pos, extra);
        }
        bool has_ref = false;
        NativeBidOutput ref = {};
        if (multiplier > 0) {
            ref = decide(input, true);
            has_ref = true;
            if (ref.mask & (1u << 0)) {
                if (!std::binary_search(candidates.begin(), candidates.end(), ref.price)) {
                    candidates.push_back(ref.price);
                    std::sort(candidates.begin(), candidates.end());
                }
            }
        }

        double known_w = 0.0, known_wc = 0.0;
        for (auto& s : samples) {
            if (s.has_next_price) {
                int64_t diff = s.value - s.next_price;
                s.carry = 0.55 * static_cast<double>(diff > 0 ? diff : 0);
                known_w += s.weight;
                known_wc += s.weight * s.carry;
            }
        }
        double fb_carry = known_w > 0.0 ? (known_wc / known_w * 0.7) : 0.0;
        for (auto& s : samples) {
            if (!s.has_next_price) s.carry = fb_carry;
        }

        int64_t max_step = steps[0];
        for (int64_t st : steps) if (st > max_step) max_step = st;
        int64_t preferred_step = max_step < 10000 ? max_step : 10000;
        double prec_unit = 1800.0 < (static_cast<double>(middle) * 0.0015) ? 1800.0 : (static_cast<double>(middle) * 0.0015);
        double precision_cost = preferred_step > 1 ? (total * prec_unit) : 0.0;

        bool has_best = false, has_ref_offer = false;
        Offer best = {}, ref_offer = {};
        for (int64_t price : candidates) {
            Offer offer = score_price(price, samples, multiplier, motifs, preferred_step, precision_cost);
            if (final_round || rank_only) {
                double limit = rank_only ? 0.125 : stressed ? 0.15 : 0.25;
                if (offer.win <= 0 || offer.win * offer.win < 3 * offer.win_squared_weights ||
                    offer.loss > limit * offer.win || offer.margin < (stressed ? 0.15 : 0.08) * price * offer.win)
                    continue;
            }
            if (has_ref && (ref.mask & (1u << 0)) && price == ref.price) {
                ref_offer = offer;
                has_ref_offer = true;
            }
            if (multiplier > 0 && (price > lower || offer.win / total < 0.35 || offer.loss > 0.125 * offer.win || offer.now <= offer.later)) {
                continue;
            }
            if (offer.score > (has_best ? best.score : 0.0)) {
                best = offer;
                has_best = true;
            }
        }

        if (multiplier > 0) {
            double benchmark = (has_ref_offer && ref_offer.score > 0.0) ? ref_offer.score : 0.0;
            double ref_win = has_ref_offer ? (ref_offer.win / total) : 0.0;
            if (!has_best || (best.win / total - ref_win < 0.12) || (best.score <= benchmark + total * static_cast<double>(middle) * 0.025)) {
                has_best = has_ref_offer;
                best = ref_offer;
                if (has_best && (ref.mask & (1u << 4))) {
                    out.model_bid_ceiling = ref.model_bid_ceiling;
                    out.mask |= (1u << 4);
                }
            }
            out.round_multiplier = static_cast<double>(multiplier) / 10.0;
            out.mask |= (1u << 8);
            if (in_has(input, 1) && input.previous_rival > 0) {
                out.previous_close_target = close_threshold(input.previous_rival, multiplier);
                out.mask |= (1u << 12);
            }
            if (previous_leader_in(input) > 0) {
                double counter_w = 0.0;
                for (const auto& s : samples) if (s.counter) counter_w += s.weight;
                out.estimated_counter_attempt = round_even_dec(counter_w / total, 10000.0);
                out.mask |= (1u << 9);
            }
        }

        int64_t guard_price = protect_third ? round_two_floor(input, samples, lower) : 0;
        bool guarded = guard_price > 0 && (!has_best || best.price < guard_price);
        if (guarded) {
            best = score_price(guard_price, samples, multiplier, motifs, preferred_step, precision_cost);
            has_best = true;
        }

        if (has_best) {
            out.action = 1; // bid
            out.price = best.price; out.mask |= (1u << 0);
            double win = best.win / total;
            out.estimated_win = round_even_dec(win, 10000.0); out.mask |= (1u << 6);
            out.estimated_loss = round_even_dec(best.loss / total, 10000.0); out.mask |= (1u << 7);
            out.stance = win >= 0.65 ? 7 : 8; // contest / buy_cheap
            if (multiplier > 0) {
                out.stance = (best.now > best.later && win >= 0.25) ? 9 : 10; // early_close / continue
                out.estimated_rival_close = round_even_dec(best.rival_win / total, 10000.0); out.mask |= (1u << 10);
                out.estimated_continue = round_even_dec(best.continues / total, 10000.0); out.mask |= (1u << 11);
            }
            out.direction = bid_direction(best.price, input);
            if (protect_third) {
                out.round_two_floor = guard_price; out.mask |= (1u << 15);
                out.blocked_rival_ceiling = close_threshold(best.price, 16) - 1; out.mask |= (1u << 14);
            }
            if (final_round && (best.price == pat_price || (high && best.price == high_offer.price))) {
                out.stance = 6;
                if (high && best.price == high_offer.price) {
                    out.stance = high_offer.stance;
                    out.reason = high_offer.reason;
                }
                if (in_has(input, 6)) {
                    out.patterned_rival_forecast = input.patterned_rival_forecast;
                    out.mask |= (1u << 13);
                }
            }
            if (guarded) record_round_two_guard(out, input, guard_price);
        }
        return out;
    }
};

static std::mutex g_init_mutex;
static ModelEngine g_engine;

static bool ensure_initialized() {
    if (g_engine.ready) return true;
    std::lock_guard<std::mutex> lock(g_init_mutex);
    if (g_engine.ready) return true;
    uint8_t key[32];
    derive_vault_key(key);
    std::vector<uint8_t> plain(sizeof(MODEL_CIPHER));
    chacha20_xor(key, MODEL_NONCE, MODEL_CIPHER, sizeof(MODEL_CIPHER), plain.data());
    SecureZeroMemory(key, sizeof(key));
    bool ok = g_engine.load_binary(plain.data(), plain.size());
    SecureZeroMemory(plain.data(), plain.size());
    return ok;
}

} // namespace

extern "C" {

__declspec(dllexport) int __stdcall hc_init() {
    return ensure_initialized() ? 1 : 0;
}

__declspec(dllexport) int __stdcall hc_meta(
    char* id_buf, int id_cap,
    char* policy_buf, int policy_cap,
    char* trained_buf, int trained_cap) {
    if (!ensure_initialized()) return 0;
    if (id_buf && id_cap > 0) strncpy_s(id_buf, static_cast<size_t>(id_cap), g_engine.model_id, _TRUNCATE);
    if (policy_buf && policy_cap > 0) strncpy_s(policy_buf, static_cast<size_t>(policy_cap), g_engine.policy_name, _TRUNCATE);
    if (trained_buf && trained_cap > 0) strncpy_s(trained_buf, static_cast<size_t>(trained_cap), g_engine.trained_before, _TRUNCATE);
    return 1;
}

__declspec(dllexport) int __stdcall hc_decide(const NativeBidInput* in_ptr, NativeBidOutput* out_ptr) {
    if (!in_ptr || !out_ptr || !ensure_initialized()) return 0;
    std::fesetround(FE_TONEAREST);
    *out_ptr = g_engine.decide(*in_ptr, false);
    return 1;
}

__declspec(dllexport) int __stdcall hc_secret(int kind, char* out_buf, int out_cap) {
    const uint8_t* nonce = nullptr;
    const uint8_t* cipher = nullptr;
    size_t len = 0;
    if (kind == 1) {
        nonce = EP_NONCE; cipher = EP_CIPHER; len = sizeof(EP_CIPHER);
    } else if (kind == 2) {
        nonce = TOK_NONCE; cipher = TOK_CIPHER; len = sizeof(TOK_CIPHER);
    } else {
        return -1;
    }
    if (!out_buf || out_cap <= static_cast<int>(len)) return static_cast<int>(len + 1);
    uint8_t key[32];
    derive_vault_key(key);
    chacha20_xor(key, nonce, cipher, len, reinterpret_cast<uint8_t*>(out_buf));
    SecureZeroMemory(key, sizeof(key));
    out_buf[len] = '\0';
    return static_cast<int>(len);
}

__declspec(dllexport) int __stdcall hc_decrypt_blob(
    int asset_id,
    const uint8_t* cipher, int cipher_len,
    uint8_t* plain, int plain_cap) {
    if (asset_id < 0 || asset_id >= ASSET_COUNT || !cipher || cipher_len <= 0 || !plain || plain_cap < cipher_len)
        return -1;
    uint8_t key[32];
    derive_vault_key(key);
    chacha20_xor(key, ASSET_NONCES + asset_id * 12, cipher, static_cast<size_t>(cipher_len), plain);
    SecureZeroMemory(key, sizeof(key));
    return cipher_len;
}

} // extern "C"
