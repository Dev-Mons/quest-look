using System.IO;
using System.Windows.Input;

namespace QuestLook.Simulator;

static class Sweep
{
    public static int Run(string folder)
    {
        Directory.CreateDirectory(folder);
        using var csv = new StreamWriter(Path.Combine(folder, "turns.csv"));
        using var log = new StreamWriter(Path.Combine(folder, "summary.txt")) { AutoFlush = true };
        csv.WriteLine("speed,start,frame_ms,delivery_ms,render_ms,tick_ms,timer_ms,final,measured,enabled,holds,end_ms,result,keys");
        int failed = 0, total = 0;
        for (int i = -179; i <= 180; i++)
        {
            if (Camera.Read(i)?.Reading.Degrees is not int d || Math.Abs((d-i+540)%360-180)>1)
                throw new Exception($"Arrow at {i} read as {Camera.Read(i)?.Reading.Degrees}");
        }
        log.WriteLine("360 rendered headings recognized within 1 degree.");
        for (int speed = 45; speed <= 720; speed += 15)
        {
            int bad = 0, count = 0, maxHolds = 0, disabled = 0;
            double maxError = 0;
            foreach (int start in new[]{-179,-90,-45,-20,-8,-4,4,8,20,45,90,179,180})
            foreach (int period in new[]{16,33,59})
            foreach (int delay in new[]{5,50,95,120})
            foreach (int lag in new[]{15,60})
            foreach (int tick in new[]{5,15})
            {
                var sim = new Simulation(start) { Rate=speed, Period=period, Delay=delay, RenderLag=lag,
                    TickPeriod=tick, TimerLatency=tick==5 ? 1 : 3 };
                sim.Toggle();
                int quiet = 0;
                while (sim.Time < 9000 && sim.Enabled)
                {
                    sim.Advance(5);
                    quiet = sim.Held == Key.None && sim.Measured is >= -3 and <= 3 ? quiet+5 : 0;
                    if (quiet >= 500) break;
                }
                double error = Math.Abs(sim.Angle);
                int holds = sim.Events.Count(x=>x.down);
                bool ok = sim.Enabled && quiet >= 500 && error <= 3.5 &&
                    sim.Events.FirstOrDefault().key == (start<0 ? Key.Q : Key.E);
                if (!ok) bad++;
                if (!sim.Enabled) disabled++;
                maxError = Math.Max(maxError,error);
                maxHolds = Math.Max(maxHolds,holds);
                count++;
                var keys = string.Join(" ",sim.Events.Select(e=>$"{e.time}{e.key}{(e.down?"+":"-")}"));
                csv.WriteLine(FormattableString.Invariant($"{speed},{start},{period},{delay},{lag},{tick},{sim.TimerLatency},{sim.Angle:F3},{sim.Measured},{sim.Enabled},{holds},{sim.Time},{(ok?"PASS":"FAIL")},{keys}"));
            }
            log.WriteLine($"{speed,3} deg/s  {count-bad}/{count}  disabled {disabled}  max error {maxError:F2}  max holds {maxHolds}");
            failed += bad;
            total += count;
        }
        log.WriteLine($"Passed {total-failed}/{total}");
        Scenarios.Run(folder,log);
        return failed == 0 ? 0 : 1;
    }
}
