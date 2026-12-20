# One PCIe physical function bound to the driver (XilinxPcieFunction.cs).

"""
One PCIe physical function of a card bound to the QDMA driver. Holds an open driver connection until closed.
`fn.connection` is the low-level driver connection (registers, config space, raw queue calls).
"""
mutable struct XilinxPcieFunction
    const service::Native.QdmaDriverService
    const connection::Native.QdmaDriverConnection
    address::PciAddress
    vendor_id::UInt16; device_id::UInt16
    subsystem_vendor_id::UInt16; subsystem_id::UInt16
    revision::UInt8
    uplink::PcieLink            # negotiated link (current speed and width)
    capability::PcieLink        # the function's maximum link
    bars::Vector{PciBar}
    qdma::QdmaInfo
    function XilinxPcieFunction(service::Native.QdmaDriverService)
        conn = open(service)
        f = new(service, conn, PciAddress(0, 0, 0), 0, 0, 0, 0, 0, PcieLink(0, 0), PcieLink(0, 0), PciBar[], QdmaInfo())
        try
            refresh!(f)
        catch
            close(conn)
            rethrow()
        end
        f
    end
end

"Linux-style name, qdma<bb><dd><f> (e.g. qdma08000)."
name(f::XilinxPcieFunction) = f.service.name
"Display name configured in the driver, if any."
product_name(f::XilinxPcieFunction) = f.service.product_name

"Re-reads device information from the driver."
function refresh!(f::XilinxPcieFunction)
    i = Native.get_device_info(f.connection)
    f.address = PciAddress(i.bus, i.device, i.func)
    f.vendor_id = i.vendor_id; f.device_id = i.device_id
    f.subsystem_vendor_id = i.subsystem_vendor_id; f.subsystem_id = i.subsystem_id
    f.revision = i.revision
    f.uplink = link_from_status(i.link_status)
    f.capability = link_from_capabilities(i.link_cap_speed_width)
    f.bars = [PciBar(b - 1, i.bars[b].size, i.bars[b].type) for b in 1:Native.MAX_BARS if i.bars[b].size > 0]
    f.qdma = QdmaInfo(i)
    f
end

"Is BAR `index` implemented on this function (from the driver's probe: no access to the BAR itself)?"
hasbar(f::XilinxPcieFunction, index::Integer) = any(b -> b.index == index, f.bars)

Base.isopen(f::XilinxPcieFunction) = isopen(f.connection)
function Base.close(f::XilinxPcieFunction)
    close(f.connection)
    close(f.service)
end
Base.show(io::IO, f::XilinxPcieFunction) =
    print(io, name(f), " [", string(f.vendor_id, base = 16, pad = 4), ":", string(f.device_id, base = 16, pad = 4), "] ", f.address)
