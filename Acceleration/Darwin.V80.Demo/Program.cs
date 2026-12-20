using ConsoleAppFramework;

using Darwin.V80.Demo;

unsafe
{
    ConsoleApp.Run(args, &CommandsApplication.ListDevices);
}
