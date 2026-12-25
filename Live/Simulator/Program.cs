using System.IO;
namespace QuestLook.Simulator;
static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] is "--test" or "--follow")
        {
            try { return args[0] == "--follow" ? Follow.Run(args[1]) : Sweep.Run(args[1]); }
            catch (Exception ex) { File.WriteAllText(Path.Combine(args[1], "error.txt"), ex.ToString()); return 2; }
        }
        return new System.Windows.Application().Run(new Lab());
    }
}
