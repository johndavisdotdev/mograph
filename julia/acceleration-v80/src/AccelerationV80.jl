"""
Host side of the Alveo V80 right-hand-side engine, on macOS.

Three layers, after the C# Darwin.V80Lib.Native / Darwin.V80Lib pair and ENGINE_HOST.md:

  • `AccelerationV80.Native`: IOKit / CoreFoundation / Mach bindings and the QDMA DriverKit extension's user client
    ABI, one method per selector;
  • the card wrapper: `enumerate_cards`, `find_card`, `XilinxAcceleratorCard`, `XilinxPcieFunction`, queue management
    (`QdmaQueueManager`: dma-ctl's dev/q/reg commands) and `QdmaQueue` for memory-mapped transfers;
  • the engine host (`RhsEngine`): the HBM memory map, the node-major layouts of ENGINE_HOST.md §3, the engine's
    registers (§4–5), and a session that provisions its QDMA queues, loads the grid's state into HBM, runs one RHS
    evaluation per Runge–Kutta stage, and deprovisions everything when closed.
"""
module AccelerationV80

import KernelAbstractions
import MographSolver

include("Native/Native.jl")
using .Native: QdmaDriverError, dma_alloc

include("types.jl")
include("amc.jl")
include("function.jl")
include("queues.jl")
include("card.jl")

include("Engine/regions.jl")
include("Engine/layout.jl")
include("Engine/registers.jl")
include("Engine/simulated.jl")
include("Engine/engine.jl")
include("Engine/firstrun.jl")

# card and queue management
export QdmaDriverError, dma_alloc
export PciAddress, PciBar, PcieLink, QdmaInfo, AmcInfo, AmcVersion
export QdmaDirections, NO_DIRECTION, H2C, C2H, BIDIRECTIONAL, QdmaQueueMode, MEMORY_MAPPED, STREAMING
export QdmaQueueState, QUEUE_NONE, QUEUE_ADDED, QUEUE_STARTED, QdmaQueueOptions, QdmaQueueStatus, QdmaDirectionStatus
export XilinxAcceleratorCard, XilinxPcieFunction, QdmaQueueManager, QdmaQueue, CardMemoryIO
export enumerate_cards, find_card, normalize_name, refresh!, primary_function, qdma_function, queues, loaded_pdi
export uplink, link_degraded, model, device_name, describe, qdma_info, set_qmax!, free_queue_indices
export add_queue!, start_queue!, stop_queue!, delete_queue!, list_queues, get_queue, dump_queue, dump_registers
export read_register, write_register, read_config, write_config, connect, write_card, read_card!, open_card_memory

# the RHS engine
export HbmRegion, REGIONS, GridBuffers, HbmAllocator, allocate!, ENGINE_SLOTS
export pack_fields!, unpack_rates!, pack_map!, pack_gauge!, pack_sources!, gauge_terms, word_buffer
export F_HAM, F_FROZEN_SHIFT, F_NO_LAPSE_DISS, F_BOX, F_PHANTOM, F_HYDRO, F_DIRECT_CROSS
export EngineParams, EngineTransport, QdmaTransport, SimulatedCard, EngineImageError, open_transport, verify_image!
export RhsEngine, EngineGrid, open_engine, simulated_engine, add_grid!, load_grid!, upload_state!, download_rates!
export start_rhs!, wait_rhs!, rhs!, engine_seconds, reference_rhs!, first_run_check

end
