// Renderer v2 pure layout planner. See deck_layout_v2.h for the full contract.
// Standard C++20 only: no WinRT, no Win32, no renderer dependencies.

#include "deck_layout_v2.h"

#include <algorithm>
#include <cmath>
#include <limits>
#include <set>
#include <tuple>
#include <utility>

namespace {

bool Fail(V2LayoutError& e, const char* code, std::string path, const char* detail) {
    e.code = code;
    e.path = std::move(path);
    e.detail = detail;
    return false;
}

std::string IndexedPath(const char* root, size_t index, const char* suffix = "") {
    std::string p(root);
    p += '[';
    p += std::to_string(index);
    p += ']';
    p += suffix;
    return p;
}

bool ValidateMetrics(const V2LayoutMetrics& m, V2LayoutError& e) {
    if (!std::isfinite(m.rowAvailableWidthDip) || !(m.rowAvailableWidthDip > 0.0)) {
        return Fail(e, "invalid_metrics", "$.metrics.rowAvailableWidthDip",
                    "rowAvailableWidthDip must be finite and greater than zero");
    }
    if (!std::isfinite(m.horizontalGapDip) || m.horizontalGapDip < 0.0) {
        return Fail(e, "invalid_metrics", "$.metrics.horizontalGapDip",
                    "horizontalGapDip must be finite and non-negative");
    }
    if (!std::isfinite(m.iconWidthDip) || !(m.iconWidthDip > 0.0)) {
        return Fail(e, "invalid_metrics", "$.metrics.iconWidthDip",
                    "iconWidthDip must be finite and greater than zero");
    }
    if (!std::isfinite(m.buttonWidthDip) || !(m.buttonWidthDip > 0.0)) {
        return Fail(e, "invalid_metrics", "$.metrics.buttonWidthDip",
                    "buttonWidthDip must be finite and greater than zero");
    }
    if (m.sliderMinDip < kCatalogV2SliderAbsMinDip) {
        return Fail(e, "invalid_metrics", "$.metrics.sliderMinDip",
                    "sliderMinDip must be at least 96");
    }
    if (m.sliderMaxDip > kCatalogV2SliderAbsMaxDip) {
        return Fail(e, "invalid_metrics", "$.metrics.sliderMaxDip",
                    "sliderMaxDip must be at most 480");
    }
    if (m.sliderMinDip > m.sliderMaxDip) {
        return Fail(e, "invalid_metrics", "$.metrics.sliderMinDip",
                    "sliderMinDip must not exceed sliderMaxDip");
    }
    if (!std::isfinite(m.textMaxFraction) || !(m.textMaxFraction > 0.0) ||
        !(m.textMaxFraction < 1.0)) {
        return Fail(e, "invalid_metrics", "$.metrics.textMaxFraction",
                    "textMaxFraction must be finite and strictly between zero and one");
    }
    if (!std::isfinite(m.textFallbackDip) || m.textFallbackDip < 0.0) {
        return Fail(e, "invalid_metrics", "$.metrics.textFallbackDip",
                    "textFallbackDip must be finite and non-negative");
    }
    if (!std::isfinite(m.textMinDip) || m.textMinDip < 0.0) {
        return Fail(e, "invalid_metrics", "$.metrics.textMinDip",
                    "textMinDip must be finite and non-negative");
    }
    if (m.tileColumns < 1) {
        return Fail(e, "invalid_metrics", "$.metrics.tileColumns",
                    "tileColumns must be at least one");
    }
    if (!std::isfinite(m.tileCellWidthDip) || !(m.tileCellWidthDip > 0.0)) {
        return Fail(e, "invalid_metrics", "$.metrics.tileCellWidthDip",
                    "tileCellWidthDip must be finite and greater than zero");
    }
    if (!std::isfinite(m.tileCellHeightDip) || !(m.tileCellHeightDip > 0.0)) {
        return Fail(e, "invalid_metrics", "$.metrics.tileCellHeightDip",
                    "tileCellHeightDip must be finite and greater than zero");
    }
    if (!std::isfinite(m.tileGapXDip) || m.tileGapXDip < 0.0) {
        return Fail(e, "invalid_metrics", "$.metrics.tileGapXDip",
                    "tileGapXDip must be finite and non-negative");
    }
    if (!std::isfinite(m.tileGapYDip) || m.tileGapYDip < 0.0) {
        return Fail(e, "invalid_metrics", "$.metrics.tileGapYDip",
                    "tileGapYDip must be finite and non-negative");
    }
    if (m.tileExistingSlots < 0) {
        return Fail(e, "invalid_metrics", "$.metrics.tileExistingSlots",
                    "tileExistingSlots must be non-negative");
    }
    if (m.tileMaxRows < 0) {
        return Fail(e, "invalid_metrics", "$.metrics.tileMaxRows",
                    "tileMaxRows must be zero (unbounded) or positive");
    }
    if (!std::isfinite(m.tileOriginXDip) || !std::isfinite(m.tileOriginYDip)) {
        return Fail(e, "invalid_metrics", "$.metrics.tileOriginXDip",
                    "tile origins must be finite");
    }
    if (!std::isfinite(m.tileCellWidthDip + m.tileGapXDip)) {
        return Fail(e, "invalid_metrics", "$.metrics.tileGapXDip",
                    "tile horizontal pitch is not finite");
    }
    if (!std::isfinite(m.tileCellHeightDip + m.tileGapYDip)) {
        return Fail(e, "invalid_metrics", "$.metrics.tileGapYDip",
                    "tile vertical pitch is not finite");
    }
    return true;
}

bool ValidateMeasuredWidths(const V2MeasuredWidths& measured, V2LayoutError& e) {
    std::set<std::tuple<std::string, std::string, std::string>> seen;
    for (size_t i = 0; i < measured.size(); ++i) {
        const V2MeasuredWidth& m = measured[i];
        if (!std::isfinite(m.widthDip) || m.widthDip < 0.0) {
            return Fail(e, "invalid_measured_widths", IndexedPath("$.measured", i, ".widthDip"),
                        "measured width must be finite and non-negative");
        }
        if (!seen.emplace(m.provider, m.row, m.slot).second) {
            return Fail(e, "invalid_measured_widths", IndexedPath("$.measured", i),
                        "duplicate measurement key (provider,row,slot)");
        }
    }
    return true;
}

const V2MeasuredWidth* FindMeasuredWidth(const V2MeasuredWidths& measured,
                                         const std::string& provider, const std::string& row,
                                         const std::string& slot) {
    for (const V2MeasuredWidth& m : measured) {
        if (m.provider == provider && m.row == row && m.slot == slot) return &m;
    }
    return nullptr;
}

bool MapCatalogKernel(CatalogKernel kernel, V2SnapshotKernel& out) {
    switch (kernel) {
        case CatalogKernel::Icon: out = V2SnapshotKernel::Icon; return true;
        case CatalogKernel::Slider: out = V2SnapshotKernel::Slider; return true;
        case CatalogKernel::TextDetail: out = V2SnapshotKernel::TextDetail; return true;
        case CatalogKernel::ButtonIcon: out = V2SnapshotKernel::ButtonIcon; return true;
    }
    return false;
}

// The compiled kernel ceiling is [96, 480]. A catalog preset and the runtime
// metrics may narrow that interval, never widen it.
bool ResolvePresetBounds(const CatalogSliderLength& cfg, double& lo, double& hi, V2LayoutError& e) {
    if (cfg.minDip > cfg.maxDip) {
        return Fail(e, "invalid_catalog", "$.catalog.primitives",
                    "slider preset minDip exceeds maxDip");
    }
    lo = std::max(static_cast<double>(cfg.minDip), static_cast<double>(kCatalogV2SliderAbsMinDip));
    hi = std::min(static_cast<double>(cfg.maxDip), static_cast<double>(kCatalogV2SliderAbsMaxDip));
    if (lo > hi) {
        return Fail(e, "invalid_catalog", "$.catalog.primitives",
                    "slider preset does not intersect the compiled kernel bounds [96,480]");
    }
    return true;
}

// Returns false only when the explicit hard minimum does not fit under the
// percentage cap. A soft fallback reservation larger than the cap is simply
// ellipsized to the cap.
bool ComputeTextWidth(const V2LayoutMetrics& m, const V2MeasuredWidth* measured, double& out) {
    const double upper = std::floor(m.rowAvailableWidthDip * m.textMaxFraction);
    if (!std::isfinite(upper)) return false;
    if (upper < m.textMinDip) return false;

    const double preferredFloor = std::max(m.textFallbackDip, m.textMinDip);
    const double lower = std::min(preferredFloor, upper); // >= textMinDip and <= upper
    const double candidate = measured != nullptr ? measured->widthDip : m.textFallbackDip;
    double width = std::min(std::max(candidate, lower), upper);
    if (!std::isfinite(width) || width < 0.0) return false;
    if (width == 0.0) width = 0.0; // normalize a possible negative zero
    out = width;
    return true;
}

bool AddFinite(double a, double b, double& out) {
    const double sum = a + b;
    if (!std::isfinite(sum)) return false;
    out = sum;
    return true;
}

bool MultiplyFinite(double a, double b, double& out) {
    const double product = a * b;
    if (!std::isfinite(product)) return false;
    out = product;
    return true;
}

// Canonical total: widths and gaps are accumulated in visual left-to-right
// order. All inputs are non-negative and finite. Overflow is reported as false
// and turns into row_no_room for rows / invalid_metrics for tile geometry.
bool OrderedTotal(const std::vector<double>& widths, double gap, double& total) {
    double sum = 0.0;
    for (size_t i = 0; i < widths.size(); ++i) {
        if (!AddFinite(sum, widths[i], sum)) return false;
        if (i + 1 < widths.size()) {
            if (!AddFinite(sum, gap, sum)) return false;
        }
    }
    total = sum;
    return true;
}

bool PlanCore(const CatalogSnapshot& catalog, const V2Snapshot& snapshot,
              const V2LayoutMetrics& metrics, const V2MeasuredWidths& measured,
              V2LayoutPlan& out, V2LayoutError& e) {
    if (!ValidateMetrics(metrics, e)) return false;
    if (!ValidateMeasuredWidths(measured, e)) return false;

    V2LayoutPlan staged;
    staged.rows.reserve(snapshot.rows.size());
    staged.tiles.reserve(snapshot.tiles.size());

    const double available = metrics.rowAvailableWidthDip;
    const double gap = metrics.horizontalGapDip;

    for (size_t ri = 0; ri < snapshot.rows.size(); ++ri) {
        const V2SnapshotRow& row = snapshot.rows[ri];
        const std::string rowPath = IndexedPath("$.rows", ri);

        const CatalogTemplate* tmpl = catalog.FindTemplate(row.templateId);
        if (tmpl == nullptr) {
            return Fail(e, "invalid_snapshot", rowPath + ".template",
                        "row template is not declared by the catalog");
        }
        if (tmpl->frame.mode != CatalogFrameMode::Row ||
            tmpl->frame.heightDip < kCatalogV2MinFrameHeightDip ||
            tmpl->frame.heightDip > kCatalogV2MaxFrameHeightDip) {
            return Fail(e, "invalid_catalog", "$.catalog.templates",
                        "catalog template does not declare a valid row frame");
        }
        const bool isFlex = tmpl->kind == CatalogTemplateKind::Flex;
        const bool flexStart = isFlex && tmpl->justify == CatalogFlexJustify::Start;
        const bool flexSpaceBetween = isFlex && tmpl->justify == CatalogFlexJustify::SpaceBetween;
        if (isFlex && !flexStart && !flexSpaceBetween) {
            return Fail(e, "invalid_catalog", "$.catalog.templates",
                        "catalog flex template has an unknown justify value");
        }
        if (row.items.empty() ||
            row.items.size() > static_cast<size_t>(kCatalogV2MaxItemsPerRow)) {
            return Fail(e, "invalid_snapshot", rowPath + ".items",
                        "row must contain between one and four items");
        }
        for (size_t a = 0; a < row.items.size(); ++a) {
            for (size_t b = 0; b < a; ++b) {
                if (row.items[a].slot == row.items[b].slot) {
                    return Fail(e, "invalid_snapshot", rowPath + ".items",
                                "row contains duplicate slots");
                }
            }
        }

        std::vector<V2PlannedPrimitive> planned;
        std::vector<double> widths;
        planned.reserve(row.items.size());
        widths.reserve(row.items.size());

        constexpr size_t kNoFill = static_cast<size_t>(-1);
        size_t fillIndex = kNoFill;
        size_t fillSliderCount = 0;
        double fillMin = 0.0;
        double fillMax = 0.0;
        bool rowNoRoom = false;
        bool rowFillSliderRejected = false;

        for (size_t j = 0; j < row.items.size(); ++j) {
            const V2SnapshotItem& item = row.items[j];
            const std::string itemPath = IndexedPath("$.rows", ri) + ".items[" + std::to_string(j) + "]";

            const CatalogPrimitive* prim = catalog.FindPrimitive(item.primitive);
            if (prim == nullptr) {
                return Fail(e, "invalid_snapshot", itemPath + ".primitive",
                            "item primitive is not declared by the catalog");
            }
            V2SnapshotKernel catalogKernel = V2SnapshotKernel::Icon;
            if (!MapCatalogKernel(prim->kernel, catalogKernel)) {
                return Fail(e, "invalid_catalog", "$.catalog.primitives",
                            "catalog primitive has an unknown kernel");
            }
            if (catalogKernel != item.kernel) {
                return Fail(e, "invalid_snapshot", itemPath + ".kernel",
                            "item kernel does not match the catalog primitive");
            }

            V2PlannedPrimitive p;
            p.slot = item.slot;
            p.primitive = item.primitive;
            p.kind = item.kernel;
            double width = 0.0;

            switch (item.kernel) {
                case V2SnapshotKernel::Icon:
                    p.stateEnabled = true;
                    p.lengthWasFill = false;
                    width = metrics.iconWidthDip;
                    break;

                case V2SnapshotKernel::ButtonIcon:
                    p.stateEnabled = item.button.enabled;
                    p.lengthWasFill = false;
                    width = metrics.buttonWidthDip;
                    break;

                case V2SnapshotKernel::TextDetail: {
                    p.stateEnabled = true;
                    p.lengthWasFill = false;
                    const V2MeasuredWidth* hit =
                        FindMeasuredWidth(measured, row.provider, row.id, item.slot);
                    if (!ComputeTextWidth(metrics, hit, width)) rowNoRoom = true;
                    break;
                }

                case V2SnapshotKernel::Slider: {
                    p.stateEnabled = item.slider.state.enabled;
                    double presetLo = 0.0;
                    double presetHi = 0.0;
                    if (!ResolvePresetBounds(prim->length, presetLo, presetHi, e)) return false;

                    if (item.slider.length.fill) {
                        if (fillSliderCount != 0) {
                            return Fail(e, "invalid_snapshot", itemPath + ".length",
                                        "at most one fill slider is allowed per row");
                        }
                        ++fillSliderCount;
                        if (flexSpaceBetween) {
                            // flex-fill requires fixed DIP slider lengths. Reject
                            // the row explicitly instead of treating fill as 0/min.
                            rowFillSliderRejected = true;
                            p.lengthWasFill = true;
                            width = 0.0;
                            break;
                        }
                        fillIndex = j;
                        fillMin = std::max(static_cast<double>(metrics.sliderMinDip), presetLo);
                        fillMax = std::min(static_cast<double>(metrics.sliderMaxDip), presetHi);
                        p.lengthWasFill = true;
                        width = 0.0; // residual is resolved once all other widths are known
                    } else {
                        if (!prim->length.allowFixed) {
                            return Fail(e, "invalid_snapshot", itemPath + ".length",
                                        "fixed length is not allowed by the catalog preset");
                        }
                        p.lengthWasFill = false;
                        width = std::clamp(static_cast<double>(item.slider.length.dip),
                                           presetLo, presetHi);
                    }
                    break;
                }

                default:
                    return Fail(e, "invalid_snapshot", itemPath + ".kernel",
                                "item has an unknown kernel value");
            }

            p.enabled = row.online && p.stateEnabled;
            p.widthDip = width;
            planned.push_back(std::move(p));
            widths.push_back(width);
        }

        auto skipRow = [&](const char* code) {
            V2LayoutDiagnostic d;
            d.code = code;
            d.provider = row.provider;
            d.row = row.id;
            staged.diagnostics.push_back(std::move(d));
        };

        if (rowFillSliderRejected) {
            skipRow("row_fill_slider_not_allowed");
            continue;
        }
        if (rowNoRoom) {
            skipRow("row_no_room");
            continue;
        }

        double total = 0.0;
        double leadingInset = 0.0;
        double gapOut = 0.0;
        double trailingInset = 0.0;
        if (flexSpaceBetween) {
            // All widths are fixed/auto (fill sliders were rejected above).
            double sum = 0.0;
            if (!OrderedTotal(widths, 0.0, sum) || !std::isfinite(sum) || sum < 0.0 ||
                !(sum < available)) {
                skipRow("row_no_room");
                continue;
            }
            const double slack = available - sum;
            if (!std::isfinite(slack) || !(slack > 0.0)) {
                skipRow("row_no_room");
                continue;
            }
            if (planned.size() == 1u) {
                leadingInset = slack * 0.5;
                gapOut = 0.0;
                total = sum;
                trailingInset = slack - leadingInset;
                if (!std::isfinite(leadingInset) || !std::isfinite(trailingInset) ||
                    leadingInset < 0.0 || trailingInset < 0.0) {
                    skipRow("row_no_room");
                    continue;
                }
            } else {
                const int gapCount = static_cast<int>(planned.size()) - 1;
                double distributedGap = slack / static_cast<double>(gapCount);
                if (!std::isfinite(distributedGap) || distributedGap < 0.0) {
                    skipRow("row_no_room");
                    continue;
                }
                // Rounding can make sum(widths) + gaps*gap exceed available by
                // an ulp; shave the distributed gap just enough to stay within
                // the exact budget (never negative, never changing item widths).
                bool settled = false;
                double candidate = 0.0;
                for (int guard = 0; guard < 64; ++guard) {
                    if (!OrderedTotal(widths, distributedGap, candidate) ||
                        !std::isfinite(candidate)) {
                        break;
                    }
                    if (candidate <= available) {
                        total = candidate;
                        settled = true;
                        break;
                    }
                    const double next = std::nextafter(distributedGap, 0.0);
                    if (!(next >= 0.0)) break;
                    distributedGap = next;
                }
                if (!settled) {
                    skipRow("row_no_room");
                    continue;
                }
                leadingInset = 0.0;
                gapOut = distributedGap;
                trailingInset = available - total;
                if (!std::isfinite(trailingInset) || trailingInset < 0.0) {
                    skipRow("row_no_room");
                    continue;
                }
            }
        } else if (fillIndex == kNoFill) {
            // Fixed template or flex-left without a fill slider: left aligned,
            // every adjacent pair separated by the caller-injected gap.
            if (!OrderedTotal(widths, gap, total) || !std::isfinite(total) || total < 0.0 ||
                total > available) {
                skipRow("row_no_room");
                continue;
            }
            if (flexStart && !(total < available)) {
                // Strict flex rule: exact fit has no room and is rejected.
                skipRow("row_no_room");
                continue;
            }
            leadingInset = 0.0;
            gapOut = planned.size() > 1u ? gap : 0.0;
            trailingInset = available - total;
        } else {
            // Fixed template or flex-left with one fill slider.
            if (fillMin > fillMax) {
                // Caller metrics and catalog preset narrow the slider range to
                // an empty intersection: no non-negative width can satisfy both.
                skipRow("row_no_room");
                continue;
            }

            // widths[fillIndex] is still zero here, so this is all other
            // primitive widths plus every inter-item gap, in visual order.
            double sumOther = 0.0;
            if (!OrderedTotal(widths, gap, sumOther) || !std::isfinite(sumOther) ||
                sumOther < 0.0 || sumOther > available) {
                skipRow("row_no_room");
                continue;
            }
            if (flexStart) {
                // Fixed widths + gaps + fill minimum must be strictly less than
                // available width; exact equality is rejected.
                const double minRequired = sumOther + fillMin;
                if (!std::isfinite(minRequired) || !(minRequired < available)) {
                    skipRow("row_no_room");
                    continue;
                }
            }
            const double residual = available - sumOther;
            if (!std::isfinite(residual) || residual < fillMin ||
                (flexStart && !(residual > fillMin))) {
                skipRow("row_no_room");
                continue;
            }

            widths[fillIndex] = std::min(residual, fillMax);

            // Re-sum in visual order. Rounding in the residual subtraction can
            // differ by an ulp from adding the fill width in its actual slot;
            // shave the fill width by at most a few ulps until the reported
            // total is strictly <= available, never crossing fillMin.
            bool settled = false;
            for (int guard = 0; guard < 64; ++guard) {
                double candidateTotal = 0.0;
                if (!OrderedTotal(widths, gap, candidateTotal)) break;
                if (candidateTotal <= available) {
                    total = candidateTotal;
                    settled = true;
                    break;
                }
                const double next = std::nextafter(widths[fillIndex], 0.0);
                if (!(next >= fillMin)) break;
                widths[fillIndex] = next;
            }
            if (!settled) {
                skipRow("row_no_room");
                continue;
            }
            leadingInset = 0.0;
            gapOut = planned.size() > 1u ? gap : 0.0;
            trailingInset = available - total;
        }

        if (!std::isfinite(total) || total < 0.0 || total > available ||
            !std::isfinite(trailingInset) || trailingInset < 0.0) {
            skipRow("row_no_room");
            continue;
        }
        double x = leadingInset;
        for (size_t j = 0; j < planned.size(); ++j) {
            if (!std::isfinite(widths[j]) || widths[j] < 0.0) {
                // Defensive: all width sources were validated above.
                return Fail(e, "layout_internal_error", "$.layout",
                            "computed a non-finite or negative primitive width");
            }
            planned[j].widthDip = widths[j];
            planned[j].xDip = x;
            if (j + 1u < planned.size()) {
                const double nextX = x + widths[j] + gapOut;
                if (!std::isfinite(nextX)) {
                    return Fail(e, "layout_internal_error", "$.layout",
                                "computed a non-finite primitive position");
                }
                x = nextX;
            }
        }

        V2RowLayout rl;
        rl.provider = row.provider;
        rl.rowId = row.id;
        rl.templateId = row.templateId;
        rl.layoutRev = row.layoutRev;
        rl.leaseEpoch = row.leaseEpoch;
        rl.online = row.online;
        rl.frameHeightDip = static_cast<double>(tmpl->frame.heightDip);
        rl.justify = flexSpaceBetween ? V2RowJustify::SpaceBetween : V2RowJustify::Start;
        rl.effectiveEnabled = row.online; // row-level gate; items carry their own enabled
        rl.totalWidthDip = total;
        rl.remainingWidthDip = available - total;
        rl.leadingInsetDip = leadingInset;
        rl.trailingInsetDip = trailingInset;
        rl.gapDip = gapOut;
        rl.items = std::move(planned);
        staged.rows.push_back(std::move(rl));
    }

    // Fixed overlay geometry is caller-injected. Native items/sizing are not
    // modeled or modified here; only appended online tiles get coordinates.
    const double pitchX = metrics.tileCellWidthDip + metrics.tileGapXDip;
    const double pitchY = metrics.tileCellHeightDip + metrics.tileGapYDip;
    const int64_t columns = static_cast<int64_t>(metrics.tileColumns);
    const int64_t start = static_cast<int64_t>(metrics.tileExistingSlots);

    for (size_t ti = 0; ti < snapshot.tiles.size(); ++ti) {
        const V2SnapshotTile& tile = snapshot.tiles[ti];
        if (!tile.online) continue; // removed from overlay; does not consume a slot

        switch (tile.kind) {
            case V2TileKind::Action:
            case V2TileKind::Toggle:
            case V2TileKind::ToggleSplit:
                break;
            default:
                return Fail(e, "invalid_snapshot", IndexedPath("$.tiles", ti, ".kind"),
                            "tile has an unknown kind value");
        }

        // i indexes emitted online tiles, so offline gaps are compacted.
        const uint64_t emitted = static_cast<uint64_t>(staged.tiles.size());
        if (emitted > static_cast<uint64_t>(std::numeric_limits<int64_t>::max() - start)) {
            return Fail(e, "invalid_snapshot", IndexedPath("$.tiles", ti),
                        "tile slot index exceeds the signed 64-bit range");
        }
        const int64_t idx = start + static_cast<int64_t>(emitted);
        const int64_t rowIndex = idx / columns;
        const int64_t colIndex = idx % columns;
        if (metrics.tileMaxRows > 0 && rowIndex >= static_cast<int64_t>(metrics.tileMaxRows)) {
            V2LayoutDiagnostic d;
            d.code = "tile_no_room";
            d.provider = tile.provider;
            d.row = tile.id; // tile id for tile-scoped diagnostic
            staged.diagnostics.push_back(std::move(d));
            continue;
        }

        double xOffset = 0.0;
        double yOffset = 0.0;
        double x = 0.0;
        double y = 0.0;
        if (!MultiplyFinite(static_cast<double>(colIndex), pitchX, xOffset) ||
            !AddFinite(metrics.tileOriginXDip, xOffset, x) ||
            !MultiplyFinite(static_cast<double>(rowIndex), pitchY, yOffset) ||
            !AddFinite(metrics.tileOriginYDip, yOffset, y)) {
            return Fail(e, "invalid_metrics", "$.metrics",
                        "computed tile overlay geometry is not finite");
        }

        V2TileLayout tl;
        tl.provider = tile.provider;
        tl.tileId = tile.id;
        tl.kind = tile.kind;
        tl.glyph = tile.glyph;
        tl.title = tile.title;
        tl.active = (tile.kind == V2TileKind::Action) ? false : (tile.hasActive && tile.active);
        tl.online = true;
        tl.effectiveEnabled = true;
        tl.slotIndex = idx;
        tl.row = rowIndex;
        tl.col = colIndex;
        tl.xDip = x;
        tl.yDip = y;
        tl.widthDip = metrics.tileCellWidthDip;
        tl.heightDip = metrics.tileCellHeightDip;
        staged.tiles.push_back(std::move(tl));
    }

    staged.ok = true;
    out = std::move(staged);
    return true;
}

} // namespace

std::string V2LayoutError::Summary() const {
    std::string s = code;
    if (!path.empty()) s += " path=" + path;
    if (!detail.empty()) s += " (" + detail + ")";
    return s;
}

bool PlanV2Layout(const CatalogSnapshot& catalog, const V2Snapshot& snapshot,
                  const V2LayoutMetrics& metrics, const V2MeasuredWidths& measured,
                  V2LayoutPlan& out, V2LayoutError* error) {
    V2LayoutError local;
    V2LayoutPlan staged; // committed to `out` only after every fallible step
    bool ok = false;
    try {
        ok = PlanCore(catalog, snapshot, metrics, measured, staged, local);
    } catch (...) {
        local = V2LayoutError{};
        local.code = "layout_internal_error";
        local.path = "$.layout";
        local.detail = "unexpected internal failure";
        ok = false;
    }
    if (ok) local = V2LayoutError{};
    if (error != nullptr) {
        try {
            *error = std::move(local);
        } catch (...) {
            return false;
        }
    }
    if (ok) out = std::move(staged); // vector move assignment is noexcept
    return ok;
}
