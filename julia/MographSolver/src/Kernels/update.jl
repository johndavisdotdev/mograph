# Small kernels around the right-hand sides: the Runge–Kutta update, the algebraic constraints, and the upkeep of
# nodes inside wormhole mouths.

"One Runge–Kutta stage: acc += b·dt·k, tmp = u0 + a·dt·k."
@kernel function rk_update!(tmp, acc, @Const(k), @Const(u0), dt, a, b)
    i = @index(Global, Linear)
    @inbounds begin
        kv = k[i] * dt
        acc[i] += b * kv
        tmp[i] = u0[i] + a * kv
    end
end

"The algebraic constraints of the BSSN variables: det γ̃ = 1, Ã traceless; floors on χ and α."
# The first stage of a step: as `rk_update!` with the accumulator and the step's starting state both `u` (which no stage
# changes), so neither needs copying first. `u + b·k·dt` is what `acc = u; acc += b·k·dt` gives, to the bit.
@kernel function rk_first!(tmp, acc, @Const(k), @Const(u), dt, a, b)
    i = @index(Global, Linear)
    @inbounds begin
        kv = k[i] * dt
        acc[i] = u[i] + b * kv
        tmp[i] = u[i] + a * kv
    end
end

# The last stage: the new state straight into `u` (what `acc += b·k·dt; u = acc` gives, to the bit).
@kernel function rk_last!(u, @Const(acc), @Const(k), dt, b)
    i = @index(Global, Linear)
    @inbounds u[i] = acc[i] + b * (k[i] * dt)
end

# The same three stages for a grid whose step other grids read in between (subcycling): they also keep the state the
# step started from and the step's dense output, u(θ) = u0 + dt·(θ·d1 + θ²·d2 + θ³·d3) for 0 ≤ θ ≤ 1, with
# d1 = k1, d2 = −3/2·k1 + k2 + k3 − 1/2·k4, d3 = 2/3·(k1 − k2 − k3 + k4). What they write to tmp, acc and u is what
# the plain stages write.
@kernel function rk_first_dense!(tmp, acc, u0, d1, d2, d3, @Const(k), @Const(u), dt, a, b)
    i = @index(Global, Linear)
    T = eltype(u)
    @inbounds begin
        kk = k[i]; kv = kk * dt; uu = u[i]
        u0[i] = uu; d1[i] = kk; d2[i] = T(-1.5) * kk; d3[i] = T(2 / 3) * kk
        acc[i] = uu + b * kv
        tmp[i] = uu + a * kv
    end
end
@kernel function rk_update_dense!(tmp, acc, d2, d3, @Const(k), @Const(u0), dt, a, b)
    i = @index(Global, Linear)
    T = eltype(u0)
    @inbounds begin
        kk = k[i]; kv = kk * dt
        d2[i] += kk; d3[i] -= T(2 / 3) * kk
        acc[i] += b * kv
        tmp[i] = u0[i] + a * kv
    end
end
@kernel function rk_last_dense!(u, d2, d3, @Const(acc), @Const(k), dt, b)
    i = @index(Global, Linear)
    T = eltype(u)
    @inbounds begin
        kk = k[i]
        d2[i] -= T(0.5) * kk; d3[i] += T(2 / 3) * kk
        u[i] = acc[i] + b * (kk * dt)
    end
end
# The state at the fraction θ of a step, from its dense output.
@kernel function dense_eval!(into, @Const(u0), @Const(d1), @Const(d2), @Const(d3), dt, th)
    i = @index(Global, Linear)
    @inbounds into[i] = u0[i] + dt * (th * (d1[i] + th * (d2[i] + th * d3[i])))
end

@kernel function enforce!(u, N, chiFloor)
    p = @index(Global, Linear) % Int32
    T = eltype(u)
    @inbounds begin
        g = @t6(q, u[off(N, p, GT + q - 1)]); At = @t6(q, u[off(N, p, AT + q - 1)])
        s = exp(-log(max(det3(g), T(1e-6))) / 3)
        gt = @t6(q, g[q] * s)
        t = tr(inv3(gt), At) / 3
        @each6 q begin
            u[off(N, p, GT + q - 1)] = gt[q]
            u[off(N, p, AT + q - 1)] = At[q] - gt[q] * t
        end
        u[off(N, p, CHI)] = max(u[off(N, p, CHI)], chiFloor)
        u[off(N, p, ALP)] = clamp(u[off(N, p, ALP)], T(1e-6), T(2))
    end
end

"""
Nodes deep inside a mouth's ball: nothing reads them; they are held at flat values so that nothing grows there.
`list` holds their (1-based) node numbers.
"""
@kernel function hold!(dst, @Const(list), N, nv)
    i = @index(Global, Linear)
    T = eltype(dst)
    @inbounds begin
        p = list[i]
        for v in Int32(0):nv-Int32(1)
            dst[off(N, p, v)] = v < NBV ? farvalue(T, v) : zero(T)
        end
    end
end

"""
Nodes inside wormhole mouths take no right-hand side (or relaxation step): between joins they keep their values, which
the other mouth's joins read. Zeroes `nv` variables from variable `first` on at the listed nodes.
"""
@kernel function zero_nodes!(k, @Const(list), N, first, nv)
    i = @index(Global, Linear)
    @inbounds begin
        p = list[i]
        for v in first:first+nv-Int32(1)
            k[off(N, p, v)] = zero(eltype(k))
        end
    end
end
