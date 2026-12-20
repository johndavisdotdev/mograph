# Between grids. A refinement box's edge nodes are filled from its parent, a parent's covered nodes from its child, a
# new box from an old one: all by this kernel, from a table made on the CPU: per axis and destination index, 8 numbers:
# the first source index (0-based) of a six-node stencil (−1: leave this node alone) and six weights.

@inline function transfer_node!(dst, src, tab, nd::Int32, Nd::Int32, ns::Int32, Ns::Int32, nv::Int32, edges::Int32, p::Int32)
    T = eltype(dst)
    ix, iy, iz = node(p, nd)
    edges != 0 && !isedge(ix, iy, iz, nd) && return nothing
    @inbounds begin
        ta = ix * Int32(8); tb = (nd + iy) * Int32(8); tc = (Int32(2) * nd + iz) * Int32(8)
        (tab[ta+1] < 0 || tab[tb+1] < 0 || tab[tc+1] < 0) && return nothing
        a0 = unsafe_trunc(Int32, tab[ta+1]); b0 = unsafe_trunc(Int32, tab[tb+1]); c0 = unsafe_trunc(Int32, tab[tc+1])
        for v in Int32(0):nv-Int32(1)
            acc = zero(T); base = v * Ns + Int32(1)
            for c in Int32(0):Int32(5)
                wc = tab[tc+Int32(2)+c]
                wc == 0 && continue
                for b in Int32(0):Int32(5)
                    wb = tab[tb+Int32(2)+b] * wc
                    wb == 0 && continue
                    row = base + ((c0 + c) * ns + b0 + b) * ns + a0
                    acc += wb * @s6(a, tab[ta+Int32(1)+a] * src[row+a-1])
                end
            end
            dst[v*Nd+p] = acc
        end
    end
    nothing
end

"Fill `dst` (nd³ nodes, nv variables) from `src` by the table; with `edges` ≠ 0 only the outer three layers."
@kernel function transfer!(dst, @Const(src), @Const(tab), nd, Nd, ns, Ns, nv, edges)
    transfer_node!(dst, src, tab, nd, Nd, ns, Ns, nv, edges, @index(Global, Linear) % Int32)
end
