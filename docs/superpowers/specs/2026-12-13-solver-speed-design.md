# Solver speed: subcycling in time, and less CPU work between steps

Asked for by John, 2026-12-13 ("Start working on subcycling in time and CPU overhead").

## Intent

The film's solve (a hole through a wormhole, 12 units of time) takes 38–48 minutes. Every refinement level steps at
the finest level's time step, and between GPU batches the CPU spends from a fifth to nearly half of the wall time on
bookkeeping. Both are to be cut, without changing what the solver computes beyond its truncation error.

## Where the time goes (measured, film solve, M5 Max)

- 6.49 M nodes on 11 levels; 6,300 steps of 0.0019; four stages a step. Level 10 (finest) holds 1.03 M nodes, level 7
  holds 2.17 M, level 0 holds 0.88 M.
- Wall 2,249–2,882 s; GPU 1,264–2,453 s (three runs; the spread is not understood and is the first thing to measure).
- The trackers run after every 4 steps (1,575 times): hole tracking, throat measurement, closure check, regrid check,
  recording, progress.

## Goals

1. Each level steps at its own time step (2:1 with its parent). Expected: the work falls from 6.49 M node-steps per
   finest step to about 1.6 M, so roughly 3.5–4× on the GPU side once the cost of interpolating in time is paid.
2. CPU time between batches under 10% of the wall time.
3. The stage 1 and stage 2 checks pass unchanged, or with tolerances changed by a ledgered ruling that states the old
   and new figure.

## Non-goals

A port off Metal; double precision; a larger time step at the finest level; new physics.

## Anti-goals

A faster solver that loses the passage (the film's solve is only just stable after the wormhole closes); a switch
that silently changes results in scenes that were not asked to change.

## Approaches

**Subcycling**

1. *Berger–Oliger, recursive, cubic in time at the edges (chosen).* A parent takes its step first and keeps its state
   and its time derivative at both ends; each child then takes two steps, and at each of its stages its edge nodes are
   filled from the parent's cubic Hermite interpolant at that stage's time. After the child's second step it is
   restricted onto the parent as today. One extra right-hand side per parent step (the derivative at the new time,
   which is also the first stage of its next step, so it is reused, not wasted).
2. *Two rates only* (levels at or above some level step fine, the rest step 2ᵏ× coarser). Half the code, about 60% of
   the gain. Rejected: the recursive form is not much more once the interpolant exists.
3. *Wide buffer zones, no interpolation in time* (the child's edge is 12 nodes deep and is simply allowed to go bad
   over a parent step). Simple, but the boxes are 39–111 nodes wide: 24 nodes of buffer is most of a small box.

**Joins under subcycling.** A join reads the far mouth's surroundings at the same time. The two mouths' grids are
laid out alike level for level (image boxes), so a join always couples grids of one level, stepped together. Where a
join's source lies on a coarser level than its destination, the source is read from that level's interpolant, as an
edge is. Levels are stepped level by level, not grid by grid.

**CPU overhead** — measured first, then, in order of what the profile shows:
1. run each tracker at its own cadence (throat measurement and closure check need every sync only near an event);
2. read only the nodes a tracker needs instead of touching whole grids;
3. move what is left that is heavy (constraint norms, slice packing) onto the GPU.

## Design

- `GridSet.Step` becomes `StepLevel(level, dt)`, recursive; the old all-together stepping stays as `StepTogether`
  behind `SolveOptions.Subcycle` (default on once the checks pass; off reproduces today's numbers exactly).
- Per grid two more buffers (state and derivative at the start of the parent's step; the end ones are U and K): +2
  state-sized buffers per grid, about +40% memory.
- A kernel `hermite` writes the parent's state at a given fraction of its step into its scratch buffer; edges and
  coarser-source joins read that.
- Trackers run once per step of the coarsest level whose box holds a hole or a mouth, and every finest sync within
  0.5 units of time of an event already seen coming (throat trapped, a hole within 2.5 radii of a mouth).
- Kreiss–Oliger dissipation, the gauge drivers and the constraint enforcement run per level at that level's step.

## Checks

- Off: bit-for-bit the same Hamiltonian norms as today on the default suite.
- On: a hole at rest, the two-hole orbit, a lone Ellis wormhole (radius held to 1% as long as today within 5%),
  rays through, the test body through, the cut join — all the existing tests, at their existing tolerances.
- On: the passage (`AHole_GoesThroughAWormhole`): through, closed, stable to the end; times within 2% of today's.
- Speed: the passage's wall time and GPU time, before and after, in the report.

## Risks

- The passage is marginal after closure; any change in truncation error can tip it. If it does, that is the same
  instability the film run is already chasing, and it is fixed there, not papered over here.
- Reflections at level edges from the time interpolation; watched by the constraint norm per level.
- The fluid's conserved variables across a subcycled edge are not flux-corrected (no refluxing). Today's stepping has
  none either; mass conservation across level edges is reported, not promised.

## My calls (say if any is wrong)

- Recursive Berger–Oliger with cubic Hermite in time, not two rates or buffer zones.
- The old stepping is kept behind a switch.
- No refluxing in this piece of work.
- CPU overhead is profiled before anything is changed; the list above is the order I expect, not a commitment.
