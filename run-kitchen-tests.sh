#!/usr/bin/env bash
# Parallel Kitchen test runner for SS14
# Splits tests into:
#   - Process 1: All unit/TDD tests + 1 E2E test (shared server instance)
#   - Process 2-N: Each remaining E2E test in its own server instance
#   - Max concurrent processes controlled by MAX_PARALLEL (default 4)
#
# Usage: bash run-kitchen-tests.sh [--max-parallel N] [--no-build]

set -uo pipefail

MAX_PARALLEL=4
NO_BUILD=""
RESULTS_DIR="TestResults/parallel"
TIMESTAMP=$(date +%Y%m%d_%H%M%S)

while [[ $# -gt 0 ]]; do
    case $1 in
        --max-parallel) MAX_PARALLEL="$2"; shift 2 ;;
        --no-build) NO_BUILD="--no-build"; shift ;;
        *) echo "Unknown option: $1"; exit 1 ;;
    esac
done

mkdir -p "$RESULTS_DIR"

# Build once upfront (unless --no-build).
if [[ -z "$NO_BUILD" ]]; then
    echo "=== Building Content.IntegrationTests ==="
    dotnet build Content.IntegrationTests --no-restore -v q 2>&1 | tail -3
    echo ""
fi

# ── Test Classification ──────────────────────────────────────────────────
# E2E tests: use simulation ticks, take 3-228s each.
# Everything else: unit/TDD, fast (~1-5s each).

E2E_TESTS=(
    # Cooking E2E tests (3-43s each)
    "Chef_CooksPreSpawnedIngredient"
    "Chef_CooksPlayerRequestedRecipe"
    "Chef_CooksBreadFromMixedDough"
    "Chef_CooksAutonomously"
    "Chef_CooksBunFromDough"
    "Chef_CooksBagelFromDough"
    "Chef_VendsFromChefVend"
    "Chef_FullChainBreadFromScratch"
    "Chef_PlayerRequestsBread_FullChain"
    "Chef_UseSinkForWater"
    "Chef_CooksPlainBurger_BunFromScratch_MeatFromLocker"
    "Chef_CooksCheeseBurger_BunFromScratch_MeatAndCheeseFromLocker"
    "Chef_VendsMeatFromChefVend_NoLocker"
    "Chef_FallsBackToLockerWhenVendorEmpty"
    "Chef_CooksBaconBurger_BunFromScratch"
    "Chef_CooksTofuBurger_BunFromScratch"
    "Chef_CooksSoylentBurger_BunFromScratch"
    "Chef_ProcessesMultipleOrders_Sequentially"
    "Chef_ProcessesMultiplePlayerOrders_ViaConversation"
    "Chef_ProcessesMultipleOrders_FromSingleSentence"
    "Chef_RequestsGardener_FullChain_WheatToBread"
    "Chef_FullChain_TwoRooms_AirlockNavigation"
    "Chef_FullChain_SimpleRoom"
    "Chef_FindsBeakerFromBackpack"
    "Chef_FindsBeakerFromVendor"
    "Chef_FindsBeakerFromLocker"
    "Chef_GardenerChain_UsesBackpackBeaker_E2E"
    "Chef_Gardener_FullyAutonomous_TwoRooms_E2E"
    "Chef_GrindsWheat_IntoFlour"
    "Chef_IntermediateShortcut_DoughToBun"
    "Chef_IntermediateShortcut_DoughSliceToBagel"
    "Chef_CooksPopcorn_FromPreSpawned"
    "Chef_CooksOnionRings_FromPreSpawned"
    "Chef_CooksBigBiteBurger_WithExtras"
    # Box map E2E tests (68-228s each)
    "Chef_BoxStation_FullAutonomous_E2E"
    "Chef_BoxStation_EvenFoodDistribution_E2E"
    "Chef_BoxStation_GardenerChain_MakesBread_E2E"
    "Chef_BoxStation_ResumeAfterGardener_E2E"
    "Chef_BoxStation_SecondWheatRequest_E2E"
    "Chef_BoxStation_SmartFridgeCleanup_E2E"
    "Chef_BoxStation_GardenerPlantsSecondWheat_E2E"
    "Chef_BoxStation_RecipeCap_E2E"
    "Chef_BoxStation_NeverStuck_3Min_E2E"
)

# Build the exclusion filter for unit/TDD process (exclude all E2E tests).
# Unit process filter: Kitchen tests MINUS E2E tests.
EXCLUDE_FILTER=""
for e2e in "${E2E_TESTS[@]}"; do
    if [[ -n "$EXCLUDE_FILTER" ]]; then
        EXCLUDE_FILTER="${EXCLUDE_FILTER}&"
    fi
    EXCLUDE_FILTER="${EXCLUDE_FILTER}FullyQualifiedName!~${e2e}"
done

# Take the first E2E to bundle with unit tests.
FIRST_E2E="${E2E_TESTS[0]}"
REMAINING_E2E=("${E2E_TESTS[@]:1}")
TOTAL_E2E=${#REMAINING_E2E[@]}

echo "=== Kitchen Test Execution Plan ==="
echo "Process 1: All unit/TDD tests + E2E: ${FIRST_E2E}"
echo "Processes 2-$((TOTAL_E2E + 1)): ${TOTAL_E2E} E2E tests (each in own process)"
echo "Max parallel: $MAX_PARALLEL"
echo ""
echo "=== Starting test execution ==="

# Track PIDs, names, and results.
declare -A PIDS
declare -A PROC_NAMES
RUNNING=0
PROC_FAILURES=0

wait_for_slot() {
    while [[ $RUNNING -ge $MAX_PARALLEL ]]; do
        for pid in "${!PIDS[@]}"; do
            if ! kill -0 "$pid" 2>/dev/null; then
                wait "$pid" || true
                local exit_code=$?
                local name="${PROC_NAMES[$pid]}"
                if [[ $exit_code -ne 0 ]]; then
                    echo "  [DONE] $name — FAILED (exit $exit_code)"
                    PROC_FAILURES=$((PROC_FAILURES + 1))
                else
                    echo "  [DONE] $name — PASSED"
                fi
                unset "PIDS[$pid]"
                unset "PROC_NAMES[$pid]"
                RUNNING=$((RUNNING - 1))
            fi
        done
        if [[ $RUNNING -ge $MAX_PARALLEL ]]; then
            sleep 2
        fi
    done
}

# ── Process 1: Unit/TDD + first E2E ─────────────────────────────────────
UNIT_FILTER="(FullyQualifiedName~Kitchen&${EXCLUDE_FILTER})|FullyQualifiedName~${FIRST_E2E}"
TRX_NAME="unit_tdd_${TIMESTAMP}"

echo "[Process 1/$(( TOTAL_E2E + 1 ))] Unit/TDD + ${FIRST_E2E}"
dotnet test Content.IntegrationTests --no-build \
    --filter "$UNIT_FILTER" \
    --logger "trx;LogFileName=${TRX_NAME}.trx" \
    --results-directory "$RESULTS_DIR" \
    > "$RESULTS_DIR/${TRX_NAME}.log" 2>&1 &
PIDS[$!]="unit_tdd"
PROC_NAMES[$!]="Unit/TDD + ${FIRST_E2E}"
RUNNING=$((RUNNING + 1))

# ── Processes 2-N: Each remaining E2E in own process ─────────────────────
PROC_NUM=2
for e2e_test in "${REMAINING_E2E[@]}"; do
    wait_for_slot

    SAFE_NAME=$(echo "$e2e_test" | tr ' ' '_')
    TRX_NAME="${SAFE_NAME}_${TIMESTAMP}"

    echo "[Process ${PROC_NUM}/$(( TOTAL_E2E + 1 ))] ${e2e_test}"
    dotnet test Content.IntegrationTests --no-build \
        --filter "FullyQualifiedName~${e2e_test}" \
        --logger "trx;LogFileName=${TRX_NAME}.trx" \
        --results-directory "$RESULTS_DIR" \
        > "$RESULTS_DIR/${TRX_NAME}.log" 2>&1 &
    PIDS[$!]="$SAFE_NAME"
    PROC_NAMES[$!]="$e2e_test"
    RUNNING=$((RUNNING + 1))
    PROC_NUM=$((PROC_NUM + 1))
done

# Wait for all remaining processes.
echo ""
echo "=== Waiting for remaining processes ==="
for pid in "${!PIDS[@]}"; do
    wait "$pid" || true
    EXIT_CODE=$?
    NAME="${PROC_NAMES[$pid]}"
    if [[ $EXIT_CODE -ne 0 ]]; then
        echo "  [DONE] $NAME — FAILED (exit $EXIT_CODE)"
        PROC_FAILURES=$((PROC_FAILURES + 1))
    else
        echo "  [DONE] $NAME — PASSED"
    fi
done

# ── Summary from TRX files ───────────────────────────────────────────────
echo ""
echo "════════════════════════════════════════════"
echo "  RESULTS SUMMARY"
echo "════════════════════════════════════════════"

TOTAL_PASSED=0
TOTAL_FAILED=0
TOTAL_SKIPPED=0
ALL_FAILURES=""

for trx in "$RESULTS_DIR"/*_${TIMESTAMP}.trx; do
    [[ -f "$trx" ]] || continue
    RESULT=$(python3 -c "
import xml.etree.ElementTree as ET
tree = ET.parse('$trx')
ns = {'t': 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010'}
p = f = s = 0
fails = []
for r in tree.findall('.//t:UnitTestResult', ns):
    o = r.get('outcome')
    if o == 'Passed': p += 1
    elif o == 'Failed':
        f += 1
        n = r.get('testName')
        m = r.find('.//t:Message', ns)
        fails.append(n + '|' + (m.text[:200].replace(chr(10),' ') if m is not None else '?'))
    else: s += 1
print(f'{p},{f},{s}')
for fl in fails:
    print('FAIL:' + fl)
" 2>/dev/null || echo "0,0,0")

    COUNTS=$(echo "$RESULT" | head -1)
    P=$(echo "$COUNTS" | cut -d, -f1)
    F=$(echo "$COUNTS" | cut -d, -f2)
    S=$(echo "$COUNTS" | cut -d, -f3)
    TOTAL_PASSED=$((TOTAL_PASSED + P))
    TOTAL_FAILED=$((TOTAL_FAILED + F))
    TOTAL_SKIPPED=$((TOTAL_SKIPPED + S))

    FAIL_LINES=$(echo "$RESULT" | grep "^FAIL:" || true)
    if [[ -n "$FAIL_LINES" ]]; then
        ALL_FAILURES="${ALL_FAILURES}${FAIL_LINES}\n"
    fi
done

TOTAL=$((TOTAL_PASSED + TOTAL_FAILED + TOTAL_SKIPPED))
echo ""
echo "Total: $TOTAL | Passed: $TOTAL_PASSED | Failed: $TOTAL_FAILED | Skipped: $TOTAL_SKIPPED"

if [[ -n "$ALL_FAILURES" ]]; then
    echo ""
    echo "Failed tests:"
    echo -e "$ALL_FAILURES" | while IFS='|' read -r name msg; do
        name="${name#FAIL:}"
        echo "  ✗ $name"
        echo "    $msg"
    done
fi

echo ""
echo "TRX files: $RESULTS_DIR/*_${TIMESTAMP}.trx"
echo "Logs:      $RESULTS_DIR/*_${TIMESTAMP}.log"
echo "════════════════════════════════════════════"

if [[ $TOTAL_FAILED -gt 0 ]]; then
    exit 1
fi
