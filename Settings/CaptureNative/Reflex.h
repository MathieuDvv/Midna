// NVAPI ABI definitions from NVIDIA/nvapi (MIT; see NVIDIA-LICENSE.txt).
#pragma once
#include <windows.h>
#include <cstdint>

class Reflex
{
    struct SleepStatus { uint32_t version; uint8_t enabled, vrr, vsync; uint32_t interval;
        uint8_t usesSleep, flip, multiplier, dynamicControl; uint32_t target; uint8_t reserved[114]; };
    struct SleepMode { uint32_t version; uint8_t enabled, boost; uint32_t interval;
        uint8_t optimizeMarkers, minQueueTime, reserved[30]; };
    struct Marker { uint32_t version; uint64_t frame; uint32_t type; uint64_t reserved0; uint8_t reserved[56]; };
    static_assert(sizeof(SleepStatus) == 136 && sizeof(SleepMode) == 44 && sizeof(Marker) == 88);

    template <typename T> static constexpr uint32_t Version = sizeof(T) | (1u << 16);
    using Query = void* (__cdecl*)(uint32_t);
    using Function = int (__cdecl*)();
    using Sleep = int (__cdecl*)(IUnknown*);
    using GetStatus = int (__cdecl*)(IUnknown*, SleepStatus*);
    using SetMode = int (__cdecl*)(IUnknown*, SleepMode*);
    using SetMarker = int (__cdecl*)(IUnknown*, Marker*);

    IUnknown* device = nullptr;
    Sleep sleep = nullptr;
    GetStatus getStatus = nullptr;
    SetMode setMode = nullptr;
    SetMarker setMarker = nullptr;
    bool configured = false, operational = false, active = false;
    uint64_t frame = 0;

    static Query Interface()
    {
        static const Query queryInterface = []() -> Query
        {
            HMODULE library = LoadLibraryExW(L"nvapi64.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
            if (!library) return nullptr;
            const auto query = reinterpret_cast<Query>(GetProcAddress(library, "nvapi_QueryInterface"));
            const auto initialize = query ? reinterpret_cast<Function>(query(0x0150e828)) : nullptr;
            // Keep NVAPI resident. The driver can still use it when the D3D device is released.
            if (initialize && initialize() == 0) return query;
            FreeLibrary(library);
            return nullptr;
        }();
        return queryInterface;
    }

public:
    bool Open(IUnknown* d3d)
    {
        device = d3d;
        const auto query = Interface();
        if (!query) return false;
        getStatus = reinterpret_cast<GetStatus>(query(0xaef96ca1));
        setMode = reinterpret_cast<SetMode>(query(0xac1ca9e0));
        sleep = reinterpret_cast<Sleep>(query(0x852cd1d2));
        setMarker = reinterpret_cast<SetMarker>(query(0xd9984c05));
        SleepStatus status{};
        status.version = Version<SleepStatus>;
        return getStatus && setMode && sleep && setMarker && getStatus(device, &status) == 0;
    }

    bool Enable()
    {
        SleepMode mode{};
        mode.version = Version<SleepMode>;
        mode.enabled = 1;
        mode.optimizeMarkers = 1;
        configured = setMode(device, &mode) == 0;
        operational = configured;
        return configured;
    }

    bool Active() const { return active; }
    void BeginFrame()
    {
        if (operational && sleep(device) != 0) operational = active = false;
        ++frame;
    }

    enum Stage : uint32_t { PrepareStart = 0, PrepareEnd = 1, RenderStart = 2, RenderEnd = 3, PresentStart = 4, PresentEnd = 5 };
    void Mark(Stage stage)
    {
        if (!operational) return;
        Marker marker{};
        marker.version = Version<Marker>;
        marker.frame = frame;
        marker.type = stage;
        if (setMarker(device, &marker) != 0) operational = active = false;
    }

    void Refresh()
    {
        if (!operational || (active && frame % 60 != 0)) return;
        SleepStatus status{};
        status.version = Version<SleepStatus>;
        active = getStatus(device, &status) == 0 && status.enabled;
    }

    ~Reflex()
    {
        if (configured)
        {
            SleepMode mode{};
            mode.version = Version<SleepMode>;
            setMode(device, &mode);
        }
    }
};
