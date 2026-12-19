/**
 * @file ItemStateHooks.cpp
 * @brief Validates native shop records and applies registered ownership state.
 */

#include "pch.h"
#include "ItemStateHooks.h"
#include "../Logger.h"

#include <Windows.h>
#include <algorithm>
#include <array>
#include <atomic>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <intrin.h>
#include <mutex>
#include <string>
#include <vector>

namespace {
#pragma region Retail guest addresses and identifiers
// RETAIL guest addresses. Do not use with another recomp/runtime until revalidated.
constexpr uint32_t kReelBuilderAddress       = 0x823652A8;
constexpr uint32_t kPlacementValidateAddress = 0x822D6E00;
constexpr uint32_t kSelectItemAddress        = 0x823673F0;
constexpr uint32_t kAccessoryColoursAddress  = 0x82365DD8;
constexpr uint32_t kShopActionAddress        = 0x824027F8;
constexpr uint32_t kShopRefreshAddress       = 0x825B3688;
constexpr uint32_t kPublisherAddress         = 0x825B1990;
constexpr uint32_t kHasMembershipAddress     = 0x825B2508;
constexpr uint32_t kTopGardenAddress         = 0x824E1158;
constexpr uint32_t kHostPlayerAddress        = 0x8252ECD0;
constexpr uint32_t kWillyCallbackAddress     = 0x824027A8;
constexpr uint32_t kLocalPlayerPointerAddress = 0x83DBED50;
constexpr uint32_t kModeFlagsAddress         = 0x83DBED7C;
// Live session slots checked for the multiplayer flag in OrdinarySinglePlayer().
constexpr uint32_t kLiveSessionSlotAddresses[] = {0x82C4A4EC, 0x82C4A4F0, 0x82C4A4F4};

// Shop selector values passed to the hooked shop functions.
constexpr uint32_t kLottieShopId = 0, kWillyShopId = 4, kPaperPetsShopId = 5;

// Item classes used by the registered entries in this file.
constexpr uint32_t kHouseItemClass = 0x13, kAccessoryItemClass = 4, kSeedItemClass = 28;
// Registration rejects item classes at or above this value for Lottie entries.
// The bound itself is an existing registration contract; its origin is not documented here.
constexpr uint32_t kLottieItemClassUpperBoundExclusive = 45;
#pragma endregion

#pragma region Guest memory layout
// Guest addresses below 0x10000 are rejected by the guarded readers.
constexpr uint32_t kMinimumGuestAddress = 0x10000;
constexpr uint32_t kWordSize = 4;

// Shop and reel rows (house/catalog/canonical/reel lists all use this stride).
constexpr uint32_t kShopRowSize = 0x24;
// Pending-queue lists store one guest row pointer per entry.
constexpr uint32_t kPointerRowSize = 4;
constexpr uint32_t kMaximumListRows = 1024;
constexpr uint32_t kMaximumEntries = 629;

// Fields of a 0x24-byte shop/reel row. Field +8 and the Willy-only field +0x14
// are compared against the values recorded at registration time; their
// meanings are not documented in the research notes, so they are not named
// semantically here.
constexpr uint32_t kRowTagOffset = 0;
constexpr uint32_t kRowItemClassOffset = 4;
constexpr uint32_t kRowField8Offset = 8;
constexpr uint32_t kRowWillyFieldOffset = 0x14;
constexpr uint32_t kRowOrdinalOffset = 0x10;
constexpr uint32_t kRowCatalogBackLinkOffset = 0x20;
// The ordinary selection path renders Sold Out when this word is zero.
constexpr uint32_t kRowSoldOutFlagOffset = 0x18;

// List header: begin pointer at +0, end pointer at +4, element stride at +0xC,
// element count at +0x10. The header is read as one 0x14-byte block.
constexpr uint32_t kListHeaderSize = 0x14;
constexpr uint32_t kListBeginOffset = 0;
constexpr uint32_t kListEndOffset = 4;
constexpr uint32_t kListStrideOffset = 0xC;
constexpr uint32_t kListCountOffset = 0x10;

// Shop controller object.
constexpr uint32_t kControllerShopIdOffset = 0x348;
constexpr uint32_t kControllerBuyerOffset = 0xA8;
constexpr uint32_t kControllerBackLinkOffset = 0x1E4;
constexpr uint32_t kControllerCatalogAddressOffset = 0x358;

// Shop avatar (the object the controller points back to).
constexpr uint32_t kAvatarCallbackOffset = 0x1728;
constexpr uint32_t kAvatarControllerOffset = 0x172C;
constexpr uint32_t kAvatarCatalogAddressOffset = 0xECC;
constexpr uint32_t kAvatarReelListOffset = 0xEE4;
constexpr uint32_t kAvatarModeOffset = 0xEC4;
constexpr uint32_t kAvatarSelectionMajorOffset = 0xF18;
constexpr uint32_t kAvatarSelectionMinorOffset = 0xF1C;

// Garden object and its workspace component.
constexpr uint32_t kGardenWorkspaceOffset = 0x4A00;
constexpr uint32_t kWorkspaceComponentOffset = 0x8E4;
constexpr uint32_t kWorkspaceLocalCursorOffset = 0x8FC;
// Each shop's catalog block sits in the workspace component at this base
// offset, advancing by the per-shop stride for the shop selector.
constexpr uint32_t kWorkspaceCatalogBaseOffset = 0x4C0C;
constexpr uint32_t kWorkspaceCatalogShopStride = 0x28;

// Local player: the pointer at kLocalPlayerPointerAddress leads to the player
// record, whose state object holds the item manager.
constexpr uint32_t kPlayerStateOffset = 0x1E70;
constexpr uint32_t kPlayerStateManagerOffset = 0x2D4;
// Multiplayer flag inside each live session slot record.
constexpr uint32_t kLiveSessionMultiplayerFlagOffset = 0x1EC;

// Item manager: pending-queue table at +0x1C and the canonical list at +8.
constexpr uint32_t kManagerQueueTableOffset = 0x1C;
constexpr uint32_t kManagerCanonicalListOffset = 8;
constexpr uint32_t kPendingQueueCount = 8;
// Queue header: queue type word at +0, followed by a list header at +4.
constexpr uint32_t kQueueHeaderSize = 0x18;
constexpr uint32_t kQueueTypeOffset = 0;
constexpr uint32_t kQueueListHeaderOffset = 4;

// Pending row: the mapped read starts at +4 and covers 0x2C bytes, i.e. the
// fields from +4 through +0x2F. RowWord() translates a row offset into an
// offset within that mapped block.
constexpr uint32_t kPendingRowFirstFieldOffset = 4;
constexpr uint32_t kPendingRowMappedSize = 0x2C;
constexpr uint32_t kPendingRowTagOffset = 4;
constexpr uint32_t kPendingRowLevelOffset = 8;
constexpr uint32_t kPendingRowAcquisitionOffset = 0xC;
constexpr uint32_t kPendingRowOrdinalOffset = 0x28;
constexpr uint32_t kPendingRowLiveMaskOffset = 0x2C;

// Placement preview and placement control.
constexpr uint32_t kPlacementPreviewTagOffset = 0x84;
constexpr uint32_t kPlacementPreviewItemClassOffset = 0x88;
constexpr uint32_t kPlacementControlModeOffset = 0;
constexpr uint32_t kPlacementControlCursorOffset = 8;
constexpr uint32_t kPlacementControlTagOffset = 0x354;
constexpr uint32_t kPlacementControlBuyerOffset = 0x130;
constexpr uint32_t kPlacementControlControllerOffset = 0x134;
constexpr uint32_t kPlacementCursorControlOffset = 0xE0;
#pragma endregion

#pragma region Hook behaviour values
// Shop action codes handled by OnShopAction. The two codes are the existing
// hook contract; their game-side meanings are not documented here.
constexpr uint32_t kShopActionCodeFirst = 0x2E;
constexpr uint32_t kShopActionCodeSecond = 0x30;
// Avatar mode value that identifies an open selection reel.
constexpr uint32_t kAvatarReelMode = 2;
// Placement control mode value that identifies a placement preview.
constexpr uint32_t kPlacementPreviewMode = 9;
// House entries are published from pending queue 5; Lottie and Paper Pets
// entries from queue 1. Seed queues are validated separately (see
// SeedQueuesMatch), but seeds still register against queue 1.
constexpr uint32_t kHouseQueue = 5;
constexpr uint32_t kLottieQueue = 1;
constexpr uint32_t kPaperPetsQueue = 1;
// Paper Pets registration accepts only this pending mask value (existing
// contract; it is the queue-1 bit, but registration does not use it as a mask).
constexpr uint32_t kAccessoryRegistrationMask = 0x2;
// Seed publication expects the entry in pending queues 2 and 3 together
// (bits 2 and 3), i.e. 0x6. Default seeds instead register with mask 0.
constexpr uint32_t kPendingSeedExpectedMask = 0x6;
// Exact (tag, ordinal) pairs accepted as default seeds. Do not generalise:
// these pairs are the existing registration contract.
constexpr uint32_t kDefaultSeedTagFirst = 441;
constexpr uint32_t kDefaultSeedOrdinalFirst = 46;
constexpr uint32_t kDefaultSeedTagSecond = 442;
constexpr uint32_t kDefaultSeedOrdinalSecond = 45;
// Existing metadata values required for the two built-in seed entries.
constexpr uint32_t kDefaultSeedLevel = 0;
constexpr uint32_t kDefaultSeedAcquisitionTrigger = 1;
constexpr uint32_t kDefaultSeedPendingMask = 0;
// Seed tag resolution groups nearby pending rows into one validated map.
constexpr uint32_t kSeedClusterGap = 0x4000;
constexpr uint32_t kSeedClusterSpan = 0x40000;
#pragma endregion

/** @brief Diagnostic bit assignments returned by the managed diagnostics export. */
enum Diagnostic : uint32_t {
    SoldOutApplied = 1u << 0,
    PlacementDenied = 1u << 1,
    GrantConfirmed = 1u << 2,
    GrantDeferred = 1u << 3,
    ReelUnqualified = 1u << 4,
    PlacementUnqualified = 1u << 5,
    GrantAttemptFailed = 1u << 6,
};

/** @brief Once-only warning bits; global and per-entry masks are stored separately. */
enum PaperPetsWarning : uint32_t {
    ReelQualificationWarning = 1u << 0,
    AccessoryRecordWarning = 1u << 1,
    ColourReelWarning = 1u << 1,
    ColourRecordWarning = 1u << 2,
    PlayerMismatchWarning = 1u << 2,
    TransactionWarning = 1u << 0,
    SelectedRowWarning = 1u << 4,
    ShopQualificationWarning = 1u << 3,
};

/**
 * @brief Immutable registered source metadata plus asynchronously published state.
 * @note Registration completes before hooks become active. Ownership and attempt
 *       markers are atomic because the managed worker and guest callbacks share them.
 */
struct Entry {
    uint32_t tag = 0;
    uint32_t ordinal = 0;
    uint32_t itemClass = 0;
    uint32_t shop = 0;
    uint32_t queue = 0;
    // The pending-row field compared against this entry's trigger: the
    // species for houses, the Gardener level for Lottie and Paper Pets,
    // and the level for seeds (seeds also check acquisitionTrigger).
    uint32_t trigger = 0;
    uint32_t acquisitionTrigger = 0;
    // Seeds only: the pending-mask value the entry must be found with.
    uint32_t expectedPendingMask = 0;
    // AP ownership, published by a managed worker; hooks never set this.
    std::atomic<bool> owned{false};
    // A destructive publication must not be repeated if it failed midway.
    std::atomic<uint32_t> attemptedManager{0};
    std::atomic<uint32_t> deferredManager{0};
    std::atomic<uint32_t> warnings{0};
};

#pragma region Hook state
const RexFabricApi* api = nullptr;
RexFabricMod* mod = nullptr;
RexFabricHookId reelHook = 0, placementHook = 0, refreshHook = 0, selectionHook = 0;
RexFabricHookId colourHook = 0, actionHook = 0;
std::array<Entry, kMaximumEntries> entries;
uint32_t entryCount = 0;  // Immutable once hooks are installed.
std::mutex registrationLock;
std::atomic<bool> active{false};
// Early publication follows AP ownership at the next matching shop refresh.
std::atomic<bool> earlyGrantsEnabled{true};
std::atomic<uint32_t> diagnostics{0};
std::atomic<uint32_t> reportedPaperPetsWarnings{0};
// Set while OnShopRefresh publishes grants, so a nested shop refresh on the
// same thread cannot re-enter the publication loop.
thread_local bool granting = false;
#pragma endregion

#pragma region Small shared helpers
bool HooksActive() {
    return active.load(std::memory_order_acquire);
}

void SetDiagnosticFlag(uint32_t bit) {
    diagnostics.fetch_or(bit, std::memory_order_relaxed);
}

bool IsKnownShopId(uint32_t shopId) {
    return shopId == kLottieShopId || shopId == kWillyShopId || shopId == kPaperPetsShopId;
}

bool HasEntryForShop(uint32_t shopId) {
    for (uint32_t i = 0; i < entryCount; ++i) {
        if (entries[i].shop == shopId) {
            return true;
        }
    }

    return false;
}

// Workspace-component offset of a shop's catalog block.
uint32_t CatalogOffsetForShop(uint32_t shopId) {
    return kWorkspaceCatalogBaseOffset + shopId * kWorkspaceCatalogShopStride;
}

void WarnPaperPetsOnce(uint32_t bit, const char* message) {
    if ((reportedPaperPetsWarnings.fetch_or(bit, std::memory_order_relaxed) & bit) == 0) {
        vivaap::Log(REXFABRIC_LOG_WARN, message);
    }
}

// Warn at most once per entry for a given warning bit, so a repeatedly
// failing reel does not flood the log for the same tag.
void WarnPaperPetsEntryOnce(Entry& entry, uint32_t bit, const std::string& message) {
    if ((entry.warnings.fetch_or(bit, std::memory_order_relaxed) & bit) == 0) {
        vivaap::Log(REXFABRIC_LOG_WARN, message);
    }
}
#pragma endregion

#pragma region Guarded guest memory access
// Narrow a guest 64-bit register value to a usable 32-bit guest address.
// Out-of-range values become 0, which the guarded readers reject.
uint32_t GuestAddress(uint64_t value) {
    if (value < kMinimumGuestAddress || value > UINT32_MAX) {
        return 0;
    }

    return static_cast<uint32_t>(value);
}

// Validate a guest range before handing out a host pointer to it. The
// range must be word-aligned, committed, non-guard, and within the
// protection needed (writable when write is set). Hooks only ever read
// through these pointers; the single write goes through api->write_u32.
const uint8_t* Map(uint32_t address, uint32_t size, bool write = false) {
    if (address < kMinimumGuestAddress ||
        (address & (kWordSize - 1)) ||
        !size ||
        size - 1 > UINT32_MAX - address) {
        return nullptr;
    }

    const auto* begin = static_cast<const uint8_t*>(api->guest_pointer(address));
    const auto* last = static_cast<const uint8_t*>(api->guest_pointer(address + size - 1));
    if (!begin || !last ||
        reinterpret_cast<uintptr_t>(last) - reinterpret_cast<uintptr_t>(begin) != size - 1) {
        return nullptr;
    }

    MEMORY_BASIC_INFORMATION region{};
    if (!VirtualQuery(begin, &region, sizeof(region)) || region.State != MEM_COMMIT ||
        (region.Protect & PAGE_GUARD)) {
        return nullptr;
    }

    const auto offset = reinterpret_cast<uintptr_t>(begin) - reinterpret_cast<uintptr_t>(region.BaseAddress);
    if (offset >= region.RegionSize || size > region.RegionSize - offset) {
        return nullptr;
    }

    switch (region.Protect & 0xff) {
    case PAGE_READWRITE:
    case PAGE_WRITECOPY:
    case PAGE_EXECUTE_READWRITE:
    case PAGE_EXECUTE_WRITECOPY:
        return begin;
    case PAGE_READONLY:
    case PAGE_EXECUTE_READ:
        return write ? nullptr : begin;
    default:
        return nullptr;
    }
}

uint32_t Word(const uint8_t* data, uint32_t offset = 0) {
    uint32_t value;
    std::memcpy(&value, data + offset, sizeof(value));
    return _byteswap_ulong(value);
}

uint16_t Half(const uint8_t* data) {
    return static_cast<uint16_t>((data[0] << 8) | data[1]);
}

bool Read(uint32_t base, uint32_t offset, uint32_t& value) {
    const auto* data = base >= kMinimumGuestAddress && offset <= UINT32_MAX - base
        ? Map(base + offset, kWordSize) : nullptr;

    if (!data) {
        return false;
    }

    value = Word(data);
    return true;
}

/**
 * @brief Validated host mapping of a guest list's element span.
 * @note begin/end remain guest addresses; rows is a temporary host mapping.
 */
struct List {
    uint32_t begin{};
    uint32_t end{};
    const uint8_t* rows{};
};
// A list header is trusted only if its stride matches the caller's
// expectation and its begin/end span is exactly count * stride, so a stale
// or foreign pointer cannot be walked as a shop row list.
bool ListFromHeader(const uint8_t* header, uint32_t stride, List& list) {
    if (Half(header + kListStrideOffset) != stride) {
        return false;
    }

    list.begin = Word(header + kListBeginOffset);
    list.end = Word(header + kListEndOffset);
    const uint32_t count = Half(header + kListCountOffset);
    if (count > kMaximumListRows || list.end < list.begin ||
        list.end - list.begin != count * stride) {
        return false;
    }

    list.rows = count ? Map(list.begin, count * stride) : nullptr;
    return count == 0 || list.rows != nullptr;
}

bool ReadList(uint32_t address, uint32_t stride, List& list) {
    const auto* header = Map(address, kListHeaderSize);
    return header && ListFromHeader(header, stride, list);
}

bool Disjoint(const List& a, const List& b) {
    return a.end <= b.begin || b.end <= a.begin;
}

Entry* FindEntry(uint32_t tag) {
    for (uint32_t i = 0; i < entryCount; ++i) {
        if (entries[i].tag == tag) {
            return &entries[i];
        }
    }

    return nullptr;
}

// Every shop hook is scoped to an ordinary single-player garden. The
// mode flags must both be zero, a local player must exist, and no live
// session slot may carry the multiplayer flag. Multiplayer gardens are
// deliberately left entirely to the native game.
bool OrdinarySinglePlayer() {
    uint32_t localPlayer = 0;
    const auto* modeFlagsData = Map(kModeFlagsAddress, 8);
    if (!modeFlagsData || Word(modeFlagsData) || Word(modeFlagsData, kWordSize) ||
        !Read(kLocalPlayerPointerAddress, 0, localPlayer) || !localPlayer) {
        return false;
    }

    for (uint32_t slotAddress : kLiveSessionSlotAddresses) {
        uint32_t session = 0, multiplayer = 0;
        if (!Read(slotAddress, 0, session) ||
            (session && (!Read(session, kLiveSessionMultiplayerFlagOffset, multiplayer) || multiplayer))) {
            return false;
        }
    }

    return true;
}

bool ReadPlayerManager(uint32_t& manager, uint32_t& localPlayer) {
    uint32_t state = 0;
    manager = localPlayer = 0;
    return OrdinarySinglePlayer() && Read(kLocalPlayerPointerAddress, 0, localPlayer) && localPlayer &&
        Read(localPlayer, kPlayerStateOffset, state) && state &&
        Read(state, kPlayerStateManagerOffset, manager) && manager >= kMinimumGuestAddress;
}
#pragma endregion

#pragma region Shop and reel qualification
// The shop/reel/catalog are separate lists of 0x24-byte rows. Do not edit canonical records.
// FindRecord reports the unique matching row, or fails on a duplicate or on
// any field that disagrees with the registered entry. A missing row is
// success with match == 0, so callers distinguish "absent" from "bad".
bool FindRecord(const List& list, const Entry& entry, uint32_t& match) {
    match = 0;
    for (uint32_t row = list.begin; row < list.end; row += kShopRowSize) {
        const auto* data = list.rows + (row - list.begin);
        if (Word(data + kRowTagOffset) != entry.tag) continue;
        if (match || Word(data + kRowItemClassOffset) != entry.itemClass ||
            Word(data + kRowField8Offset) != 0 ||
            Word(data + kRowOrdinalOffset) != entry.ordinal ||
            (entry.shop == kWillyShopId && Word(data + kRowWillyFieldOffset) != 0))
            return false;
        match = row;
    }
    return true;
}

// FindRecord plus a presence requirement: true only for exactly one row.
bool TryFindRecord(const List& list, const Entry& entry, uint32_t& match) {
    return FindRecord(list, entry, match) && match != 0;
}

/** @brief Resolved local-shop references used during guarded record validation. */
struct Shop {
    uint32_t buyer{};
    uint32_t catalogAddress{};
    uint32_t workspace{};
    List catalog;
    List canonical;
};

// Qualify a shop controller for a specific shop selector and resolve the
// catalog and canonical lists it points at. The read order matters: the
// garden is fetched from the game only after the controller's shop id and
// buyer have been confirmed, and the catalog address must be exactly the
// block derived from the garden workspace. The catalog and canonical lists
// must not overlap, so a row found in one can never be mistaken for a row
// in the other. Failing qualification is fail-closed for the caller.
bool QualifyShop(RexFabricCall* call, uint32_t controller, uint32_t expectedShop, Shop& shop) {
    uint32_t shopId = 0, localPlayer = 0, state = 0, manager = 0, component = 0;
    if (!OrdinarySinglePlayer() || !Read(controller, kControllerShopIdOffset, shopId) || shopId != expectedShop ||
        !Read(controller, kControllerBuyerOffset, shop.buyer) || !Read(kLocalPlayerPointerAddress, 0, localPlayer) ||
        !localPlayer || shop.buyer != localPlayer) return false;

    const uint32_t garden = GuestAddress(api->call_guest(call, kTopGardenAddress, nullptr, 0));
    const uint32_t catalogOffset = CatalogOffsetForShop(expectedShop);
    if (!Read(garden, kGardenWorkspaceOffset, shop.workspace) ||
        !Read(shop.workspace, kWorkspaceComponentOffset, component) || !component ||
        component > UINT32_MAX - catalogOffset ||
        !Read(controller, kControllerCatalogAddressOffset, shop.catalogAddress) ||
        shop.catalogAddress != component + catalogOffset ||
        !Read(localPlayer, kPlayerStateOffset, state) || !Read(state, kPlayerStateManagerOffset, manager)) return false;

    return ReadList(shop.catalogAddress, kShopRowSize, shop.catalog) &&
        ReadList(manager + kManagerCanonicalListOffset, kShopRowSize, shop.canonical) &&
        Disjoint(shop.catalog, shop.canonical);
}
#pragma endregion

#pragma region Reel qualification
// Resolve the reel list owned by an avatar, having already confirmed that
// the avatar belongs to the expected shop (see the callers). The checks run
// in the original order: controller back-link, avatar catalog address,
// full shop qualification (which fetches the garden), catalog agreement,
// reel-list bounds, and finally disjointness of the reel from both the
// catalog and canonical lists. A reel that overlaps either list must not
// be edited, because a write would hit the game's real stock.
bool QualifyShopReel(RexFabricCall* call, uint32_t avatar, uint32_t controller,
                     uint32_t shopId, Shop& shop, List& reel) {
    uint32_t backLink = 0, avatarCatalog = 0;
    return Read(controller, kControllerBackLinkOffset, backLink) && backLink == avatar &&
        Read(avatar, kAvatarCatalogAddressOffset, avatarCatalog) &&
        QualifyShop(call, controller, shopId, shop) &&
        avatarCatalog == shop.catalogAddress &&
        avatar <= UINT32_MAX - kAvatarReelListOffset &&
        ReadList(avatar + kAvatarReelListOffset, kShopRowSize, reel) &&
        Disjoint(reel, shop.catalog) && Disjoint(reel, shop.canonical);
}

// Resolve the reel row the avatar currently has selected, from its
// major/minor selection fields. The major field indexes groups of four
// rows, matching the original selection arithmetic.
bool TryResolveReelSelection(uint32_t avatar, const List& reel,
                             uint64_t& index, const uint8_t*& rowData) {
    uint32_t major = 0, minor = 0;
    if (!Read(avatar, kAvatarSelectionMajorOffset, major) ||
        !Read(avatar, kAvatarSelectionMinorOffset, minor)) return false;
    index = static_cast<uint64_t>(major) * kPointerRowSize + minor;
    if (index >= (reel.end - reel.begin) / kShopRowSize) return false;
    rowData = reel.rows + static_cast<size_t>(index) * kShopRowSize;
    return true;
}

// Mark one reel row Sold Out for an unowned entry. The owned flag is
// re-read here, matching the original hooks, because ownership can change
// while a hook runs. Only the derived reel row is written; catalog and
// canonical records are never touched.
void MarkReelRowSoldOut(uint32_t reelRow, const uint8_t* rowData, const Entry& entry) {
    if (!entry.owned.load(std::memory_order_acquire) &&
        Word(rowData + kRowSoldOutFlagOffset) != 0) {
        api->write_u32(reelRow + kRowSoldOutFlagOffset, 0);
        SetDiagnosticFlag(SoldOutApplied);
    }
}
#pragma endregion

#pragma region Shop hook callbacks
// Called AFTER the original reel builder. The shop's ordinary selection path
// reads row+0x18 and renders native Sold Out when it is zero.
void OnReelBuilt(RexFabricCall* call, void*) {
    const uint32_t itemClass = static_cast<uint32_t>(api->get_gpr(call, 4));
    bool inspect = false;
    if (HooksActive())
        for (uint32_t i = 0; i < entryCount; ++i)
            inspect |= entries[i].itemClass == itemClass;
    const uint32_t avatar = inspect ? GuestAddress(api->get_gpr(call, 3)) : 0;
    api->call_next(call);
    if (!avatar || !HooksActive()) {
        return;
    }

    uint32_t callback = 0, controller = 0, shopId = 0;
    if (!Read(avatar, kAvatarCallbackOffset, callback) || callback != kWillyCallbackAddress ||
        !Read(avatar, kAvatarControllerOffset, controller) || !Read(controller, kControllerShopIdOffset, shopId) ||
        !IsKnownShopId(shopId)) {
        return;
    }

    Shop shop;
    List reel;
    if (!QualifyShopReel(call, avatar, controller, shopId, shop, reel)) {
        SetDiagnosticFlag(ReelUnqualified);
        if (shopId == kPaperPetsShopId) {
            WarnPaperPetsOnce(ReelQualificationWarning, "Paper Pets reel qualification failed; access restrictions require a matching local shop.");
        }

        return;
    }

    // No managed callback on the game thread: a C# worker publishes owned bits.
    for (uint32_t i = 0; i < entryCount; ++i) {
        auto& entry = entries[i];
        if (entry.shop != shopId || entry.itemClass != itemClass ||
            entry.owned.load(std::memory_order_acquire)) {
            continue;
        }

        uint32_t reelRow = 0, catalogRow = 0, canonicalRow = 0;
        if (!FindRecord(reel, entry, reelRow) ||
            !FindRecord(shop.catalog, entry, catalogRow) ||
            !FindRecord(shop.canonical, entry, canonicalRow)) {
            SetDiagnosticFlag(ReelUnqualified);
            if (entry.shop == kPaperPetsShopId) {
                WarnPaperPetsEntryOnce(entry, AccessoryRecordWarning, "Accessory reel record qualification failed for tag " + std::to_string(entry.tag));
            }

            continue;
        }
        // An item not yet unlocked by vanilla is absent from the reel.
        if (!reelRow) {
            continue;
        }

        const auto* rowData = reel.rows + (reelRow - reel.begin);
        if (!catalogRow || !canonicalRow || Word(rowData + kRowCatalogBackLinkOffset) != catalogRow ||
            !Map(reelRow + kRowSoldOutFlagOffset, kWordSize, true)) {
            SetDiagnosticFlag(ReelUnqualified);
            if (entry.shop == kPaperPetsShopId) {
                WarnPaperPetsEntryOnce(entry, AccessoryRecordWarning, "Accessory reel record qualification failed for tag " + std::to_string(entry.tag));
            }

            continue;
        }
        MarkReelRowSoldOut(reelRow, rowData, entry);
    }
}

// Colour choices are copies of one accessory row, so duplicate tags in this
// particular reel are expected. Catalog and canonical records remain unique.
void OnAccessoryColours(RexFabricCall* call, void*) {
    const uint32_t avatar = GuestAddress(api->get_gpr(call, 3));
    api->call_next(call);
    if (!HooksActive() || !avatar) {
        return;
    }

    uint32_t callback = 0, controller = 0, shopId = 0;
    if (!Read(avatar, kAvatarCallbackOffset, callback) || callback != kWillyCallbackAddress ||
        !Read(avatar, kAvatarControllerOffset, controller) || !Read(controller, kControllerShopIdOffset, shopId) ||
        shopId != kPaperPetsShopId) {
        return;
    }

    Shop shop;
    List reel;
    if (!QualifyShopReel(call, avatar, controller, kPaperPetsShopId, shop, reel)) {
        SetDiagnosticFlag(ReelUnqualified);
        WarnPaperPetsOnce(ColourReelWarning, "Paper Pets colour reel qualification failed.");
        return;
    }

    for (uint32_t i = 0; i < entryCount; ++i) {
        auto& entry = entries[i];
        if (entry.shop != kPaperPetsShopId || entry.owned.load(std::memory_order_acquire)) {
            continue;
        }

        uint32_t catalogRow = 0, canonicalRow = 0;
        // Every colour copy of this accessory must look like the registered
        // entry and point at a writable Sold Out flag, before any write.
        bool found = false, allRowsValid = true;
        for (uint32_t row = reel.begin; row < reel.end; row += kShopRowSize) {
            const auto* rowData = reel.rows + (row - reel.begin);
            if (Word(rowData + kRowTagOffset) != entry.tag) {
                continue;
            }

            found = true;
            if (Word(rowData + kRowItemClassOffset) != entry.itemClass ||
                Word(rowData + kRowField8Offset) != 0 ||
                Word(rowData + kRowOrdinalOffset) != entry.ordinal ||
                !Map(row + kRowSoldOutFlagOffset, kWordSize, true)) {
                allRowsValid = false;
            }
        }
        if (!found) {
            continue;
        }

        if (!allRowsValid || !TryFindRecord(shop.catalog, entry, catalogRow) ||
            !TryFindRecord(shop.canonical, entry, canonicalRow)) {
            SetDiagnosticFlag(ReelUnqualified);
            WarnPaperPetsEntryOnce(entry, ColourRecordWarning, "Accessory colour record qualification failed for tag " + std::to_string(entry.tag));
            continue;
        }
        for (uint32_t row = reel.begin; row < reel.end; row += kShopRowSize) {
            const auto* rowData = reel.rows + (row - reel.begin);
            if (Word(rowData + kRowTagOffset) == entry.tag &&
                Word(rowData + kRowCatalogBackLinkOffset) != catalogRow) {
                allRowsValid = false;
            }
        }
        if (!allRowsValid) {
            SetDiagnosticFlag(ReelUnqualified);
            WarnPaperPetsEntryOnce(entry, ColourRecordWarning, "Accessory colour record qualification failed for tag " + std::to_string(entry.tag));
            continue;
        }
        for (uint32_t row = reel.begin; row < reel.end; row += kShopRowSize) {
            const auto* rowData = reel.rows + (row - reel.begin);
            if (Word(rowData + kRowTagOffset) == entry.tag) {
                MarkReelRowSoldOut(row, rowData, entry);
            }
        }
    }
}

// The controller receives the selected reel row in r5, including for colour
// variants. Verify the selected address, rather than requiring a unique tag.
bool QualifyAccessoryAction(RexFabricCall* call, uint32_t controller,
                            uint32_t selected, const Entry& entry) {
    uint32_t avatar = 0, callback = 0, owner = 0, mode = 0;
    uint32_t catalogRow = 0, canonicalRow = 0;
    Shop shop;
    List reel;
    if (!Read(controller, kControllerBackLinkOffset, avatar) || !avatar ||
        !Read(avatar, kAvatarCallbackOffset, callback) || callback != kWillyCallbackAddress ||
        !Read(avatar, kAvatarControllerOffset, owner) || owner != controller ||
        !Read(avatar, kAvatarModeOffset, mode) || mode != kAvatarReelMode ||
        !QualifyShopReel(call, avatar, controller, kPaperPetsShopId, shop, reel)) return false;

    uint64_t index = 0;
    const uint8_t* rowData = nullptr;
    if (!TryResolveReelSelection(avatar, reel, index, rowData) ||
        selected != reel.begin + index * kShopRowSize) return false;
    return Word(rowData + kRowTagOffset) == entry.tag &&
        Word(rowData + kRowItemClassOffset) == kAccessoryItemClass &&
        Word(rowData + kRowField8Offset) == 0 &&
        Word(rowData + kRowOrdinalOffset) == entry.ordinal &&
        TryFindRecord(shop.catalog, entry, catalogRow) &&
        TryFindRecord(shop.canonical, entry, canonicalRow) &&
        Word(rowData + kRowCatalogBackLinkOffset) == catalogRow;
}

void OnShopAction(RexFabricCall* call, void*) {
    const uint32_t action = static_cast<uint32_t>(api->get_gpr(call, 4));
    if (!HooksActive() || (action != kShopActionCodeFirst && action != kShopActionCodeSecond)) {
        api->call_next(call);
        return;
    }
    const uint32_t controller = GuestAddress(api->get_gpr(call, 3));
    const uint32_t selected = GuestAddress(api->get_gpr(call, 5));
    uint32_t shopId = 0, tag = 0;
    if (!Read(controller, kControllerShopIdOffset, shopId) || shopId != kPaperPetsShopId) {
        api->call_next(call);
        return;
    }
    if (!Read(selected, 0, tag)) {
        // An unreadable transaction row cannot safely be passed to the game.
        SetDiagnosticFlag(PlacementUnqualified);
        WarnPaperPetsOnce(SelectedRowWarning, "Paper Pets acquisition denied: the selected row could not be read.");
        api->set_gpr(call, 3, 0);
        return;
    }
    Entry* entry = FindEntry(tag);
    if (!entry || entry->shop != kPaperPetsShopId || entry->owned.load(std::memory_order_acquire)) {
        api->call_next(call);
        return;
    }

    if (!QualifyAccessoryAction(call, controller, selected, *entry)) {
        SetDiagnosticFlag(PlacementUnqualified);
        WarnPaperPetsEntryOnce(*entry, TransactionWarning, "Accessory transaction qualification failed for tag " + std::to_string(tag));
    }
    // Fail closed for a known unreceived accessory even if provenance could not
    // be fully verified. Confirmation cleanup is performed by the caller.
    if (!entry->owned.load(std::memory_order_acquire)) {
        api->set_gpr(call, 3, 0);
        SetDiagnosticFlag(PlacementDenied);
        return;
    }
    api->call_next(call);
}

// Decide whether a placement preview must be denied. Denial requires the
// whole chain to line up: preview tag/class, placement-preview mode, the
// same tag in the cursor, a qualified shop whose buyer is the cursor's
// buyer, and the cursor being the shop workspace's local cursor and
// pointing back at this control. Any break in the chain means the preview
// is not provably an AP-controlled purchase, so it is left to the game.
bool ShouldDenyPlacement(RexFabricCall* call) {
    const uint32_t preview = GuestAddress(api->get_gpr(call, 4));
    uint32_t tag = 0, itemClass = 0;
    if (!Read(preview, kPlacementPreviewTagOffset, tag) ||
        !Read(preview, kPlacementPreviewItemClassOffset, itemClass)) return false;
    Entry* entry = FindEntry(tag);
    if (!entry || entry->itemClass != itemClass ||
        entry->owned.load(std::memory_order_acquire)) return false;

    const uint32_t placementControl = GuestAddress(api->get_gpr(call, 3));
    uint32_t mode = 0, tagInCursor = 0, buyer = 0, controller = 0;
    uint32_t cursor = 0, localCursor = 0, cursorControl = 0;
    uint32_t catalogRow = 0, canonicalRow = 0;
    Shop shop;
    const bool qualified = Read(placementControl, kPlacementControlModeOffset, mode) && mode == kPlacementPreviewMode &&
        Read(placementControl, kPlacementControlTagOffset, tagInCursor) && tagInCursor == tag &&
        Read(placementControl, kPlacementControlBuyerOffset, buyer) &&
        Read(placementControl, kPlacementControlControllerOffset, controller) &&
        QualifyShop(call, controller, entry->shop, shop) && buyer == shop.buyer &&
        Read(placementControl, kPlacementControlCursorOffset, cursor) &&
        Read(shop.workspace, kWorkspaceLocalCursorOffset, localCursor) &&
        cursor == localCursor && Read(cursor, kPlacementCursorControlOffset, cursorControl) &&
        cursorControl == placementControl && TryFindRecord(shop.catalog, *entry, catalogRow) &&
        TryFindRecord(shop.canonical, *entry, canonicalRow);
    if (!qualified) {
        SetDiagnosticFlag(PlacementUnqualified);
    }
    return qualified;
}

void OnPlacement(RexFabricCall* call, void*) {
    if (HooksActive() && ShouldDenyPlacement(call)) {
        // Validator returns false before clone, coin debit, or house construction.
        api->set_gpr(call, 3, 0);
        SetDiagnosticFlag(PlacementDenied);
        return;
    }
    api->call_next(call);
}

// Guard selection itself, before immediate one-time purchase side effects and
// before the controller opens a placement cursor. Only actual Lottie reel rows
// are eligible; class/category navigation and every unregistered row pass on.
void OnSelectItem(RexFabricCall* call, void*) {
    const uint32_t avatar = GuestAddress(api->get_gpr(call, 3));
    uint32_t mode = 0, callback = 0, controller = 0;
    Shop shop;
    List reel;
    if (HooksActive() &&
        Read(avatar, kAvatarModeOffset, mode) && mode == kAvatarReelMode &&
        Read(avatar, kAvatarCallbackOffset, callback) && callback == kWillyCallbackAddress &&
        Read(avatar, kAvatarControllerOffset, controller) &&
        QualifyShopReel(call, avatar, controller, kLottieShopId, shop, reel)) {
        uint64_t index = 0;
        const uint8_t* rowData = nullptr;
        if (TryResolveReelSelection(avatar, reel, index, rowData)) {
            Entry* entry = FindEntry(Word(rowData + kRowTagOffset));
            uint32_t reelRow = 0, catalogRow = 0, canonicalRow = 0;
            if (entry && entry->shop == kLottieShopId &&
                !entry->owned.load(std::memory_order_acquire) &&
                FindRecord(reel, *entry, reelRow) && reelRow == reel.begin + index * kShopRowSize &&
                TryFindRecord(shop.catalog, *entry, catalogRow) &&
                TryFindRecord(shop.canonical, *entry, canonicalRow) &&
                Word(rowData + kRowCatalogBackLinkOffset) == catalogRow &&
                !entry->owned.load(std::memory_order_acquire)) {
                SetDiagnosticFlag(PlacementDenied);
                return;
            }
        }
    }
    api->call_next(call);
}

#pragma endregion

#pragma region Pending queue validation and publication
// Batched maps below are used immediately and never held across a guest call or write.
// Null means the combined range is not mappable; callers then use the original per-field Reads.
const uint8_t* MapPendingRow(uint32_t row) {
    if (row < kMinimumGuestAddress ||
        row > UINT32_MAX - (kPendingRowFirstFieldOffset + kPendingRowMappedSize)) {
        return nullptr;
    }

    return Map(row + kPendingRowFirstFieldOffset, kPendingRowMappedSize);
}

uint32_t RowWord(const uint8_t* mapped, uint32_t rowOffset) {
    return Word(mapped, rowOffset - kPendingRowFirstFieldOffset);
}

// Read one pending row's tag, ordinal, queue-specific trigger and live mask.
// The mapped fast path is used only when the trigger offset lies inside the
// mapped block (offset 0x30 would fall outside it); otherwise the original
// per-field reads are used, reading exactly the same four fields.
bool ReadPendingRowTriggerFields(uint32_t row, uint32_t triggerOffset, uint32_t& tag,
                                 uint32_t& ordinal, uint32_t& trigger, uint32_t& liveMask) {
    if (const auto* mapped = triggerOffset <= kPendingRowLiveMaskOffset ? MapPendingRow(row) : nullptr) {
        tag = RowWord(mapped, kPendingRowTagOffset);
        ordinal = RowWord(mapped, kPendingRowOrdinalOffset);
        trigger = RowWord(mapped, triggerOffset);
        liveMask = RowWord(mapped, kPendingRowLiveMaskOffset);
        return true;
    }
    return Read(row, kPendingRowTagOffset, tag) && Read(row, kPendingRowOrdinalOffset, ordinal) &&
        Read(row, triggerOffset, trigger) && Read(row, kPendingRowLiveMaskOffset, liveMask);
}

// Read one pending row's seed fields: ordinal, level, acquisition trigger
// and live mask. Seeds need level and acquisition separately, unlike the
// single queue trigger used by the other entry types.
bool ReadPendingRowSeedFields(uint32_t row, uint32_t& ordinal, uint32_t& level,
                              uint32_t& acquisition, uint32_t& liveMask) {
    if (const auto* mapped = MapPendingRow(row)) {
        ordinal = RowWord(mapped, kPendingRowOrdinalOffset);
        level = RowWord(mapped, kPendingRowLevelOffset);
        acquisition = RowWord(mapped, kPendingRowAcquisitionOffset);
        liveMask = RowWord(mapped, kPendingRowLiveMaskOffset);
        return true;
    }
    return Read(row, kPendingRowOrdinalOffset, ordinal) && Read(row, kPendingRowLevelOffset, level) &&
        Read(row, kPendingRowAcquisitionOffset, acquisition) && Read(row, kPendingRowLiveMaskOffset, liveMask);
}

// Queue type at +0 and list header at +4 from one map.
bool ReadQueueList(uint32_t queue, uint32_t expectedType, List& list) {
    if (const auto* data = queue >= kMinimumGuestAddress &&
            queue <= UINT32_MAX - kQueueHeaderSize
            ? Map(queue, kQueueHeaderSize) : nullptr) {
        return Word(data + kQueueTypeOffset) == expectedType &&
            ListFromHeader(data + kQueueListHeaderOffset, kPointerRowSize, list);
    }

    uint32_t type = 0;
    return Read(queue, kQueueTypeOffset, type) && type == expectedType &&
        ReadList(queue + kQueueListHeaderOffset, kPointerRowSize, list);
}

// Scan-local tag resolution. Everything below lives only until SeedQueuesMatch returns; no guest
// call, write or publication happens in between, and nothing is kept for a later scan.
bool ClusterEligible(uint32_t row) {
    return row >= kMinimumGuestAddress && !(row & (kWordSize - 1)) &&
        row <= UINT32_MAX - (kPendingRowFirstFieldOffset + kPendingRowMappedSize);
}

// Tags (row+4) for rows[lo, hi), sorted and unique. One validated Map covers the whole range when it
// can; otherwise the range is halved, down to the original single-row Read.
bool ResolveTags(const std::vector<uint32_t>& rows, size_t lo, size_t hi, std::vector<uint32_t>& tags) {
    if (hi - lo > 1) {
        const uint32_t first = rows[lo], last = rows[hi - 1];
        if (const auto* mapped = Map(first + 4, last - first + 4)) {
            for (size_t i = lo; i < hi; ++i) {
                tags[i] = Word(mapped, rows[i] - first);
            }

            return true;
        }
        const size_t mid = lo + (hi - lo) / 2;
        return ResolveTags(rows, lo, mid, tags) && ResolveTags(rows, mid, hi, tags);
    }
    return Read(rows[lo], 4, tags[lo]);
}

// Groups nearby eligible rows into bounded ranges; every other row is read individually.
bool ResolveAllTags(const std::vector<uint32_t>& rows, std::vector<uint32_t>& tags) {
    const size_t n = rows.size();
    for (size_t i = 0; i < n;) {
        size_t j = i + 1;
        if (ClusterEligible(rows[i])) {
            while (j < n && ClusterEligible(rows[j]) && rows[j] - rows[j - 1] <= kSeedClusterGap &&
                   rows[j] - rows[i] <= kSeedClusterSpan) {
                ++j;
            }
        }

        if (!ResolveTags(rows, i, j, tags)) {
            return false;
        }

        i = j;
    }
    return true;
}

// Seeds use the same mutable metadata pointer in q1 and q2. Check all eight
// queues so no duplicate pointer, alternative row or unexplained registration
// can reach the destructive publisher. Mask 0 is also used after publication.
bool SeedQueuesMatch(uint32_t manager, const Entry& entry, uint32_t mask, uint32_t& metadata) {
    uint32_t queues = 0;
    if (!Read(manager, kManagerQueueTableOffset, queues)) return false;
    uint32_t table[kPendingQueueCount]{};
    bool haveTable = false;
    if (const auto* mapped = queues >= kMinimumGuestAddress &&
            queues <= UINT32_MAX - kPendingQueueCount * kWordSize
            ? Map(queues, kPendingQueueCount * kWordSize) : nullptr) {
        for (uint32_t i = 0; i < kPendingQueueCount; ++i) {
            table[i] = Word(mapped, i * kWordSize);
        }

        haveTable = true;
    }
    // Validate every queue header and copy its bounded list of row pointers.
    std::vector<uint32_t> occurrences;
    size_t queueEnd[kPendingQueueCount]{};
    for (uint32_t q = 1; q <= kPendingQueueCount; ++q) {
        uint32_t queue = 0;
        List pending;
        if (haveTable) {
            queue = table[q - 1];
        } else if (!Read(queues, (q - 1) * kWordSize, queue)) {
            return false;
        }

        if (!ReadQueueList(queue, q, pending)) {
            return false;
        }

        for (uint32_t p = pending.begin; p < pending.end; p += kWordSize) {
            occurrences.push_back(Word(pending.rows + (p - pending.begin)));
        }

        queueEnd[q - 1] = occurrences.size();
    }

    // Read each distinct row tag once, grouping nearby rows into validated ranges.
    std::vector<uint32_t> rows(occurrences);
    std::sort(rows.begin(), rows.end());
    rows.erase(std::unique(rows.begin(), rows.end()), rows.end());
    std::vector<uint32_t> tags(rows.size());
    if (!ResolveAllTags(rows, tags)) {
        return false;
    }

    // Evaluate each queue in its original order against the captured tags.
    size_t index = 0;
    for (uint32_t q = 1; q <= kPendingQueueCount; ++q) {
        uint32_t matches = 0;
        for (; index < queueEnd[q - 1]; ++index) {
            const uint32_t row = occurrences[index];
            const uint32_t tag = tags[std::lower_bound(rows.begin(), rows.end(), row) - rows.begin()];
            if (tag != entry.tag) {
                continue;
            }

            uint32_t ordinal = 0, level = 0, acquisition = 0, liveMask = 0;
            // The duplicate / differing-metadata rejection happens before
            // the row's fields are read, exactly as before.
            if (++matches > 1 || (metadata && metadata != row)) {
                return false;
            }

            if (!ReadPendingRowSeedFields(row, ordinal, level, acquisition, liveMask)) {
                return false;
            }

            if (ordinal != entry.ordinal || level != entry.trigger ||
                acquisition != entry.acquisitionTrigger || liveMask != mask) {
                return false;
            }

            metadata = row;
        }

        if (matches != ((mask & (1u << q)) ? 1u : 0u)) {
            return false;
        }
    }
    return metadata != 0;
}

// Validate a unique registration with exactly the expected single queue.
// Keep this contract unchanged for houses, ordinary Lottie items and accessories.
bool FindPendingRow(uint32_t manager, const Entry& entry, uint32_t& mask) {
    uint32_t queues = 0, queue = 0;
    if (!Read(manager, kManagerQueueTableOffset, queues) ||
        !Read(queues, (entry.queue - 1) * kWordSize, queue)) {
        return false;
    }

    List pending;
    if (!ReadQueueList(queue, entry.queue, pending)) {
        return false;
    }
    bool found = false;
    // The trigger lives at a queue-dependent offset: queue 1 at +8, queue 5 at +0x18.
    const uint32_t triggerOffset = kPendingRowFirstFieldOffset + entry.queue * kWordSize;
    for (uint32_t p = pending.begin; p < pending.end; p += kWordSize) {
        const uint32_t row = Word(pending.rows + (p - pending.begin));
        uint32_t tag = 0, ordinal = 0, trigger = 0, currentMask = 0;
        if (!ReadPendingRowTriggerFields(row, triggerOffset, tag, ordinal, trigger, currentMask)) {
            return false;
        }

        if (tag != entry.tag) {
            continue;
        }

        if (found || ordinal != entry.ordinal || trigger != entry.trigger ||
            currentMask != (1u << entry.queue)) {
            return false;
        }

        mask = currentMask;
        found = true;
    }
    return found;
}

// Publish one owned entry through the native publisher and confirm the
// result. The entry is marked attempted BEFORE the publisher runs, so a
// publisher that fails part-way through is never blindly retried for this
// manager. Seeds need extra confirmation: the shared metadata row must
// have drained to mask 0, the queues must match mask 0, and a canonical
// record must exist. seedMetadata is only meaningful for seeds.
bool PublishEntry(RexFabricCall* call, uint32_t manager, Entry& entry,
                  uint32_t liveMask, uint32_t seedMetadata) {
    entry.attemptedManager.store(manager, std::memory_order_release);

    const uint64_t grantArgs[4] = {manager, entry.tag, liveMask, entry.ordinal};
    api->call_guest(call, kPublisherAddress, grantArgs, 4);

    const uint64_t membershipArgs[2] = {manager, entry.tag};
    bool confirmed =
        api->call_guest(call, kHasMembershipAddress, membershipArgs, 2) != 0;

    if (entry.itemClass == kSeedItemClass && confirmed) {
        uint32_t remainingMask = 0, canonicalRow = 0;
        List canonical;
        confirmed = Read(seedMetadata, kPendingRowLiveMaskOffset, remainingMask) &&
            remainingMask == 0 &&
            SeedQueuesMatch(manager, entry, 0, seedMetadata) &&
            ReadList(manager + kManagerCanonicalListOffset, kShopRowSize, canonical) &&
            TryFindRecord(canonical, entry, canonicalRow);
    }
    return confirmed;
}

// Called BEFORE vanilla shop refresh so newly published items can appear in
// its normal derived catalog. The only guest-thread mutation is call_guest.
void OnShopRefresh(RexFabricCall* call, void*) {
    if (HooksActive() &&
        earlyGrantsEnabled.load(std::memory_order_acquire) && !granting &&
        IsKnownShopId(static_cast<uint32_t>(api->get_gpr(call, 4)))) {
        const uint32_t refreshShop = static_cast<uint32_t>(api->get_gpr(call, 4));
        uint32_t manager = 0, localPlayer = 0;
        bool refreshQualified = HasEntryForShop(refreshShop);
        if (refreshQualified && (refreshShop == kLottieShopId || refreshShop == kPaperPetsShopId)) {
            // Lottie and Paper Pets refreshes must carry this shop's own
            // catalog block as their parameter; Willy refreshes carry a
            // different parameter and are qualified by the manager alone.
            const uint32_t params = GuestAddress(api->get_gpr(call, 3));
            const uint32_t garden = GuestAddress(api->call_guest(call, kTopGardenAddress, nullptr, 0));
            uint32_t workspace = 0, component = 0;
            const uint32_t catalogOffset = CatalogOffsetForShop(refreshShop);
            refreshQualified = Read(garden, kGardenWorkspaceOffset, workspace) &&
                Read(workspace, kWorkspaceComponentOffset, component) && component >= kMinimumGuestAddress &&
                component <= UINT32_MAX - catalogOffset && params == component + catalogOffset;
        }
        if (refreshQualified && ReadPlayerManager(manager, localPlayer)) {
            if (refreshShop == kPaperPetsShopId &&
                GuestAddress(api->call_guest(call, kHostPlayerAddress, nullptr, 0)) != localPlayer) {
                SetDiagnosticFlag(GrantDeferred);
                WarnPaperPetsOnce(PlayerMismatchWarning, "Paper Pets publication deferred: the local and host player do not match.");
                api->call_next(call);
                return;
            }

            granting = true;
            for (uint32_t i = 0; i < entryCount; ++i) {
                auto& entry = entries[i];
                if (entry.shop != refreshShop ||
                    !entry.owned.load(std::memory_order_acquire) ||
                    entry.attemptedManager.load(std::memory_order_acquire) == manager) {
                    continue;
                }

                const uint64_t membershipArgs[2] = {manager, entry.tag};
                if (api->call_guest(call, kHasMembershipAddress, membershipArgs, 2) != 0) {
                    continue;
                }

                uint32_t liveMask = 0, seedMetadata = 0;
                const bool isSeed = entry.itemClass == kSeedItemClass;
                if (isSeed) {
                    liveMask = entry.expectedPendingMask;
                }

                // Default seeds should already be canonical. Without membership
                // and valid pending alternatives, defer rather than fabricate a row.
                const bool pendingValid = isSeed
                    ? liveMask == kPendingSeedExpectedMask && SeedQueuesMatch(manager, entry, liveMask, seedMetadata)
                    : FindPendingRow(manager, entry, liveMask);
                if (!pendingValid) {
                    SetDiagnosticFlag(GrantDeferred);
                    if (entry.shop == kPaperPetsShopId &&
                        entry.deferredManager.exchange(manager, std::memory_order_relaxed) != manager) {
                        vivaap::Log(
                            REXFABRIC_LOG_WARN,
                            "Accessory publication deferred for tag " +
                                std::to_string(entry.tag) + ": pending row did not match.");
                    }

                    continue;
                }

                const bool confirmed = PublishEntry(call, manager, entry, liveMask, seedMetadata);
                if (confirmed) {
                    SetDiagnosticFlag(GrantConfirmed);
                    if (entry.shop == kPaperPetsShopId) {
                        vivaap::Log(
                            REXFABRIC_LOG_INFO,
                            "Native accessory unlock published for tag " +
                                std::to_string(entry.tag));
                    }
                } else {
                    SetDiagnosticFlag(GrantAttemptFailed);
                    if (entry.shop == kPaperPetsShopId) {
                        vivaap::Log(
                            REXFABRIC_LOG_ERROR,
                            "Native accessory publication failed for tag " +
                                std::to_string(entry.tag) +
                                "; not retrying for this manager.");
                    }
                }
            }
            granting = false;
        } else if (refreshShop == kPaperPetsShopId) {
            WarnPaperPetsOnce(
                ShopQualificationWarning,
                "Paper Pets publication deferred: shop or player manager qualification failed.");
        }
    }
    api->call_next(call);
}
#pragma endregion

} // anonymous namespace

namespace vivaap {
void InitializeItemStateHooks(const RexFabricApi* fabric, RexFabricMod* owner) {
    api = fabric;
    mod = owner;
}

void ShutdownItemStateHooks() {
    earlyGrantsEnabled.store(false, std::memory_order_release);
    active.store(false, std::memory_order_release);

    if (refreshHook) {
        api->unhook(refreshHook);
    }

    if (actionHook) {
        api->unhook(actionHook);
    }

    if (colourHook) {
        api->unhook(colourHook);
    }

    if (selectionHook) {
        api->unhook(selectionHook);
    }

    if (placementHook) {
        api->unhook(placementHook);
    }

    if (reelHook) {
        api->unhook(reelHook);
    }

    refreshHook = actionHook = colourHook = selectionHook = placementHook = reelHook = 0;
}
}

#pragma region Managed registration exports
extern "C" REXFABRIC_MOD_EXPORT int32_t VivaApHouseRegister(
    uint32_t tag, uint32_t ordinal, uint32_t species) {
    std::lock_guard lock(registrationLock);
    if (active.load() || !api || !tag || !species || ordinal >= kMaximumEntries) {
        return 0;
    }

    if (FindEntry(tag) || entryCount == kMaximumEntries) {
        return 0;
    }

    auto& entry = entries[entryCount++];
    entry.tag = tag;
    entry.ordinal = ordinal;
    entry.itemClass = kHouseItemClass;
    entry.shop = kWillyShopId;
    entry.queue = kHouseQueue;
    entry.trigger = species;
    entry.owned.store(false);
    entry.attemptedManager.store(0);
    return 1;
}

extern "C" REXFABRIC_MOD_EXPORT int32_t VivaApLottieRegister(
    uint32_t tag, uint32_t ordinal, uint32_t itemClass, uint32_t level) {
    std::lock_guard lock(registrationLock);
    // The caller supplies verified GeneralStore metadata for an in-scope item.
    // The pending-row check enforces a single ordinary level condition.
    if (active.load() || !api || !tag || ordinal >= kMaximumEntries || level <= 1 ||
        itemClass >= kLottieItemClassUpperBoundExclusive ||
        itemClass == kHouseItemClass || itemClass == kSeedItemClass ||
        FindEntry(tag) || entryCount == kMaximumEntries) {
        return 0;
    }

    auto& entry = entries[entryCount++];
    entry.tag = tag;
    entry.ordinal = ordinal;
    entry.itemClass = itemClass;
    entry.shop = kLottieShopId;
    entry.queue = kLottieQueue;
    entry.trigger = level;
    entry.owned.store(false);
    entry.attemptedManager.store(0);
    return 1;
}

extern "C" REXFABRIC_MOD_EXPORT int32_t VivaApAccessoryRegister(
    uint32_t tag, uint32_t ordinal, uint32_t itemClass, uint32_t level, uint32_t mask) {
    std::lock_guard lock(registrationLock);
    if (active.load() || !api || !tag || ordinal >= kMaximumEntries || level <= 1 ||
        itemClass != kAccessoryItemClass || mask != kAccessoryRegistrationMask ||
        FindEntry(tag) || entryCount == kMaximumEntries) {
        return 0;
    }

    auto& entry = entries[entryCount++];
    entry.tag = tag;
    entry.ordinal = ordinal;
    entry.itemClass = itemClass;
    entry.shop = kPaperPetsShopId;
    entry.queue = kPaperPetsQueue;
    entry.trigger = level;
    entry.owned.store(false);
    entry.attemptedManager.store(0);
    entry.deferredManager.store(0);
    entry.warnings.store(0);
    return 1;
}

extern "C" REXFABRIC_MOD_EXPORT int32_t VivaApSeedRegister(
    uint32_t tag, uint32_t ordinal, uint32_t itemClass, uint32_t level,
    uint32_t acquisition, uint32_t mask) {
    std::lock_guard lock(registrationLock);
    const bool defaultSeed =
        ((tag == kDefaultSeedTagFirst && ordinal == kDefaultSeedOrdinalFirst) ||
         (tag == kDefaultSeedTagSecond && ordinal == kDefaultSeedOrdinalSecond)) &&
        level == kDefaultSeedLevel &&
        acquisition == kDefaultSeedAcquisitionTrigger &&
        mask == kDefaultSeedPendingMask;
    const bool pendingSeed = level > 1 && acquisition == tag && mask == kPendingSeedExpectedMask;
    if (active.load() || !api || !tag || ordinal >= kMaximumEntries ||
        itemClass != kSeedItemClass || (!defaultSeed && !pendingSeed) ||
        FindEntry(tag) || entryCount == kMaximumEntries) {
        return 0;
    }

    auto& entry = entries[entryCount++];
    entry.tag = tag;
    entry.ordinal = ordinal;
    entry.itemClass = itemClass;
    entry.shop = kLottieShopId;
    entry.queue = kLottieQueue;
    entry.trigger = level;
    entry.acquisitionTrigger = acquisition;
    entry.expectedPendingMask = mask;
    entry.owned.store(false);
    entry.attemptedManager.store(0);
    return 1;
}
#pragma endregion

#pragma region Hook preparation and state exports
extern "C" REXFABRIC_MOD_EXPORT int32_t VivaApHousePrepare() {
    std::lock_guard lock(registrationLock);
    if (active.load()) {
        return 1;
    }

    if (!entryCount || !api || !mod ||
        api->size < offsetof(RexFabricApi, get_cvar) + sizeof(api->get_cvar) ||
        !api->is_hookable || !api->hook || !api->unhook || !api->call_next ||
        !api->get_gpr || !api->set_gpr || !api->call_guest || !api->guest_pointer ||
        !api->read_u32 || !api->write_u32) {
        return 0;
    }

    bool hasLottie = false, hasPaperPets = false;
    for (uint32_t i = 0; i < entryCount; ++i) {
        hasLottie |= entries[i].shop == kLottieShopId;
        hasPaperPets |= entries[i].shop == kPaperPetsShopId;
    }
    if (!api->is_hookable(kReelBuilderAddress) ||
        !api->is_hookable(kPlacementValidateAddress) ||
        (hasLottie && !api->is_hookable(kSelectItemAddress)) ||
        (hasPaperPets && (!api->is_hookable(kAccessoryColoursAddress) ||
                          !api->is_hookable(kShopActionAddress) || !api->is_hookable(kHostPlayerAddress))) ||
        !api->is_hookable(kShopRefreshAddress) ||
        !api->is_hookable(kPublisherAddress) ||
        !api->is_hookable(kHasMembershipAddress) || !api->is_hookable(kTopGardenAddress)) {
        return 0;
    }

    reelHook = api->hook(mod, kReelBuilderAddress, OnReelBuilt, nullptr);
    if (!reelHook) {
        return 0;
    }
    placementHook = api->hook(mod, kPlacementValidateAddress, OnPlacement, nullptr);
    if (!placementHook) {
        vivaap::ShutdownItemStateHooks();
        return 0;
    }
    if (hasLottie) {
        selectionHook = api->hook(mod, kSelectItemAddress, OnSelectItem, nullptr);
    }
    if (hasLottie && !selectionHook) {
        vivaap::ShutdownItemStateHooks();
        return 0;
    }
    if (hasPaperPets) {
        colourHook = api->hook(mod, kAccessoryColoursAddress, OnAccessoryColours, nullptr);
        if (!colourHook) {
            vivaap::ShutdownItemStateHooks();
            return 0;
        }
        actionHook = api->hook(mod, kShopActionAddress, OnShopAction, nullptr);
        if (!actionHook) {
            vivaap::ShutdownItemStateHooks();
            return 0;
        }
    }
    refreshHook = api->hook(mod, kShopRefreshAddress, OnShopRefresh, nullptr);
    if (!refreshHook) {
        vivaap::ShutdownItemStateHooks();
        return 0;
    }
    active.store(true, std::memory_order_release);
    return 1;
}

extern "C" REXFABRIC_MOD_EXPORT int32_t VivaApHouseEnableEarlyGrants(int32_t enabled) {
    if (enabled != 0 && enabled != 1) {
        return 0;
    }

    earlyGrantsEnabled.store(enabled == 1, std::memory_order_release);
    return 1;
}

extern "C" REXFABRIC_MOD_EXPORT int32_t VivaApItemSetOwned(uint32_t tag, int32_t owned) {
    if (owned != 0 && owned != 1) {
        return 0;
    }

    Entry* entry = FindEntry(tag);
    if (!entry) {
        return 0;
    }

    entry->owned.store(owned == 1, std::memory_order_release);
    return 1;
}
extern "C" REXFABRIC_MOD_EXPORT int32_t VivaApHouseSetOwned(uint32_t tag, int32_t owned) {
    return VivaApItemSetOwned(tag, owned);
}
extern "C" REXFABRIC_MOD_EXPORT uint32_t VivaApHouseTakeDiagnostics() {
    return diagnostics.exchange(0, std::memory_order_relaxed);
}
#pragma endregion
