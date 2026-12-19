# A finished solve in a file, to render from again without solving: the whole record (the slices light is traced
# through, the bodies' records, the notes and events), but not the grids (gone when a solve ends), the light data's
# cache (made again on first use) or a body's thrust (the host's function; a loaded solve is only rendered from).
#
# The file: one line, "mograph-solve <format> <length of the key>", then the key, then the record in Julia's own
# serialization, then an HMAC-SHA256 of everything before it (32 bytes). The key is the caller's: whatever names the
# scene and options the solve was made for, so that a file is never rendered for a scene it was not solved for. A
# record whose layout has changed since (another format) is refused, not misread.
#
# Julia's deserialization rebuilds whatever types and functions a file names, so reading a file is running it. Hence
# the signature: made with a key kept on this machine only (`solvekeypath`, the owner's alone), and checked over the
# whole file before anything in it is deserialized. A file made elsewhere, or changed since, is refused unread.

"The layout of a saved solve: raised whenever `Solved` or what it holds changes."
const SAVED_FORMAT = 3      # 2: stage 3's wormhole inputs (the record's types changed); 3: the disks' gas
const SAVED_MAGIC = "mograph-solve"
const MAC_BYTES = 32

"Where this machine's key for signing saved solves is: MOGRAPH_SOLVE_KEY, or ~/.config/mograph/solve.key."
solvekeypath() = get(ENV, "MOGRAPH_SOLVE_KEY", joinpath(homedir(), ".config", "mograph", "solve.key"))

"This machine's signing key; made (32 random bytes, readable by the owner only) the first time it is wanted, if `create`."
function solvekey(; create = false)
    path = solvekeypath()
    if !isfile(path)
        create || error("no key to check saved solves with ($path): this machine has saved none")
        mkpath(dirname(path))
        tmp = path * ".$(getpid()).part"
        open(tmp, "w") do io
            chmod(tmp, 0o600)
            write(io, rand(Random.RandomDevice(), UInt8, MAC_BYTES))
        end
        mv(tmp, path; force = true)
    end
    filemode(path) & 0o077 == 0 || error("the key for saved solves ($path) can be read by others: make it the owner's only (chmod 600)")
    k = read(path)
    length(k) == MAC_BYTES || error("the key for saved solves ($path) is not $MAC_BYTES bytes")
    k
end

"The HMAC-SHA256 under `key` of the first `n` bytes of the file `path`, read in pieces."
function filemac(path, n, key)
    ctx = SHA.HMAC_CTX(SHA.SHA2_256_CTX(), key)
    buf = Vector{UInt8}(undef, 1 << 24)
    open(path, "r") do io
        left = n
        while left > 0
            m = readbytes!(io, buf, min(left, length(buf)))
            m == 0 && error("$path ended early")
            SHA.update!(ctx, view(buf, 1:m)); left -= m
        end
    end
    SHA.digest!(ctx)
end

"Save a finished solve to `path` for the scene `key` names (written to a file beside it first, then moved into place)."
function savesolved(path::AbstractString, s::Solved, key::AbstractString)
    s.field === nothing || error("a solve can only be saved once it has finished")
    mac = solvekey(create = true)
    bodies = [(c = deepcopy(b); c.thrust = nothing; c) for b in s.bodies]
    light = s.light; saved = s.bodies
    tmp = path * ".part"
    try
        s.light = nothing; s.bodies = bodies
        open(tmp, "w") do io
            k = codeunits(String(key))
            write(io, "$SAVED_MAGIC $SAVED_FORMAT $(length(k))\n"); write(io, k)
            serialize(io, s)
        end
    finally
        s.light = light; s.bodies = saved
    end
    sig = filemac(tmp, filesize(tmp), mac)
    open(io -> write(io, sig), tmp, "a")
    mv(tmp, path; force = true)
    path
end

"""
A solve saved by `savesolved` on this machine for the scene `key` names. Errors, reading nothing of the record, if the
file is not one, is of another layout, was made for another scene, or was not signed here (made elsewhere, or changed).
"""
function loadsolved(path::AbstractString, key::AbstractString)
    n = filesize(path)
    open(path, "r") do io
        head = split(readline(io))
        (length(head) == 3 && head[1] == SAVED_MAGIC && tryparse(Int, head[3]) !== nothing) || error("$path is not a saved solve")
        f = tryparse(Int, head[2])
        f == SAVED_FORMAT || error("$path was saved in another layout (format $(head[2]); this solver reads $SAVED_FORMAT): solve again")
        k = String(read(io, parse(Int, head[3])))
        k == key || error("$path was made for another scene (or other solve options): solve again")
        n > position(io) + MAC_BYTES || error("$path is not a saved solve")
        mac = solvekey()
        seek(io, n - MAC_BYTES); sig = read(io, MAC_BYTES)
        # compared in full whatever the first difference (no early exit)
        reduce(|, sig .⊻ filemac(path, n - MAC_BYTES, mac)) == 0 || error("$path was not signed on this machine (made elsewhere, or changed since): it is not read")
        seek(io, 0); readline(io); skip(io, length(codeunits(k)))
        s = deserialize(io)
        s isa Solved || error("$path is not a saved solve")
        s
    end
end
