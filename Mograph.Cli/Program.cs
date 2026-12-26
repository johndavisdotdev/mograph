using Mograph.Cli;

// mograph: render frames and films, run solves, and show or edit projects, with no window.
// Exit codes: 0 done; 1 the command could not be done (the reason is on stderr); 2 the command line was not understood.

const string Usage = """
    usage: mograph COMMAND ...

      render P.json --out F.png [--at S] [--camera ID] [--size WxH] [--supersample N] [--numerical] [--light-speed U] [--no-grid]
                    [--solve draft|normal|high] [--solve-span S] [--solver julia|metal] [--load-solve F] [--save-solve F]
      film P.json --out F.mp4|.mov [--camera ID] [--from S] [--to S] [--fps N] [--size WxH] [--codec h264|prores] [--ffmpeg PATH]
                    and render's scene options (--to is the project's end by default)
      takes P.json --out DIR [--cameras ID,ID] [--from S] [--to S] [--fps N] [--size WxH] [--supersample N] [--ffmpeg PATH] [--no-encode|--encode-only]
                    and render's scene options: every camera's frames in DIR/ID/frames, resumable (frame n is film time n/fps; frames two
                    cameras share are rendered once), then DIR/ID.mov (ProRes) and DIR/ID.mp4 (H.264) with a timecode track. A frame
                    made from another project file, build or options is stale and rendered again; --encode-only renders nothing
                    and encodes the frames on disk as they are
      solve P.json --quality draft|normal|high --save F [--span S] [--light-speed U]
      hiprender P.json --out F.png [--at S] [--camera ID] [--size WxH] [--steps N]
      swarm P.json --summary F.json [--cache DIR] [--camera ID]
                    runs (or reads from DIR's cache) the swarm layer's craft through the scene's gravity and writes who escaped,
                    was captured or stranded, and when each capture is seen from the camera (default swarm)
      paths P.json --layers ID,ID --out F.json [--fps N] [--to S]
                    where the simulation takes those layers' bodies, every 1/fps s to --to (default 30 fps, to the project's end), as
                    mograph-paths/1 JSON: t, the drawn position x and velocity v (units, units/s), and the time each went through a wormhole

      project show P.json [--json]
      project set P.json LAYER PARAM VALUE
      project add-layer P.json KIND [--name N] [--param NAME=VALUE]... [--path F] [--target LAYER] [--type T]
      project remove-layer|hide|show P.json LAYER
      project key P.json LAYER|camera|scene PARAM --at S --value V
      project camera P.json [--pos X,Y,Z] [--yaw D] [--pitch D] [--roll D] [--fov D]

    LAYER is a layer's name or id. Times are seconds (2.5) or timecodes (00:00:02:15).
    project commands write the file back; add --out F to write elsewhere.
    """;

if (args.Length == 0) { Console.Error.WriteLine(Usage); return 2; }
if (args[0] is "-h" or "--help" or "help") { Console.WriteLine(Usage); return 0; }
var rest = args.Skip(1).ToList();
try
{
    return args[0] switch
    {
        "render" => await RenderCommands.Render(rest),
        "film" => await RenderCommands.Film(rest),
        "takes" => await RenderCommands.Takes(rest),
        "solve" => await RenderCommands.Solve(rest),
        "hiprender" => await RenderCommands.HipRender(rest),
        "paths" => PathsCommand.Paths(rest),
        "swarm" => SwarmCommand.Swarm(rest),
        "project" => ProjectCommands.Run(rest),
        var other => throw new UsageException($"there is no command “{other}”; the commands are render, film, takes, solve, paths, swarm, hiprender and project"),
    };
}
catch (UsageException e) { Console.Error.WriteLine($"mograph: {e.Message}\n(mograph --help lists the commands)"); return 2; }
catch (CliException e) { Console.Error.WriteLine($"mograph: {e.Message}"); return 1; }
catch (Exception e) { Console.Error.WriteLine($"mograph: {e.GetType().Name}: {e.Message}"); return 1; }
