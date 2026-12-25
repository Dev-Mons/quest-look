using System.IO;
using System.Windows.Input;

namespace QuestLook.Simulator;

static class Follow
{
    public static (int move, int rest, int speed) Next(Random random)
    {
        int move = random.Next(100,401)*10;
        int rest = random.Next(300,501)*10;
        int speed = random.Next(10,91)*(random.Next(2)==0 ? -1 : 1);
        return (move, rest, speed);
    }

    public static int Run(string folder)
    {
        Directory.CreateDirectory(folder);
        using var report = new StreamWriter(Path.Combine(folder, "follow.txt"));
        using var cycles = new StreamWriter(Path.Combine(folder, "cycles.csv"));
        cycles.WriteLine("rate,time_ms,target_deg_s,moving_ms,rest_ms,freeze,mean_moving_error,max_moving_error,settle_ms,final_error,enabled");
        int failed = 0;
        foreach (int rate in new[]{120,180,45,90,360,720})
        {
            var random = new Random(2318);
            var sim = rate == 120 ? new Simulation(90){ Rate=120 } :
                new Simulation(0){ Rate=rate, Period=59, Delay=90, RenderLag=45 };
            var settles = new List<int>();
            var motion = new List<double>();
            int misses = 0, freezes = 0, heldAfterFreeze = 0;
            sim.Toggle();
            while (sim.Time < 3600000 && sim.Enabled)
            {
                var (move, rest, speed) = Next(random);
                bool freeze = rate != 120 && random.Next(10)==0;
                sim.TargetSpeed = speed;
                double peak = 0, sum = 0;
                for (int t=0; t<move && sim.Enabled; t+=10)
                {
                    if (freeze && t==500) { sim.Freeze(350); freezes++; }
                    sim.Advance(10);
                    if (freeze && t==700 && sim.Held != Key.None) heldAfterFreeze++;
                    double error = Math.Abs(sim.Angle);
                    motion.Add(error);
                    sum += error;
                    peak = Math.Max(peak,error);
                }
                sim.TargetSpeed = 0;
                int quiet = 0;
                for (int t=0; t<rest && sim.Enabled; t+=10)
                {
                    sim.Advance(10);
                    quiet = sim.Held == Key.None && sim.Measured is >= -3 and <= 3 && Math.Abs(sim.Angle)<=3.5 ? quiet+10 : 0;
                }
                int settle = quiet>=500 ? rest-quiet : -1;
                if (settle<0) misses++;
                else settles.Add(settle);
                cycles.WriteLine(FormattableString.Invariant($"{rate},{sim.Time},{speed},{move},{rest},{freeze},{sum*10/move:F2},{peak:F2},{settle},{sim.Angle:F2},{sim.Enabled}"));
            }
            settles.Sort();
            motion.Sort();
            if (!sim.Enabled || misses>0 || heldAfterFreeze>0) failed++;
            report.WriteLine($"{rate} deg/s  {sim.Time} ms  {settles.Count} settled  {misses} missed  {freezes} freezes  {heldAfterFreeze} unsafe  {sim.Status}  enabled={sim.Enabled}");
            if (settles.Count>0) report.WriteLine($"  settle p95 {settles[(int)(settles.Count*.95)]} ms, max {settles[^1]} ms, moving mean {motion.Average():F2} deg, p95 {motion[(int)(motion.Count*.95)]:F2} deg");
            if (!sim.Enabled) File.WriteAllLines(Path.Combine(folder, $"failure-{rate}.txt"),sim.History);
        }
        return failed==0 ? 0 : 1;
    }
}
