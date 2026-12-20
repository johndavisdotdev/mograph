using Darwin.V80Lib;

namespace Darwin.V80.Demo;

public class CommandsApplication
{
    public static void ListDevices()
    {
        var cards = XilinxAcceleratorCard.Enumerate()
            .ToList();
        foreach (var card in cards)
        {
            Console.WriteLine(card);
        }
    }
}