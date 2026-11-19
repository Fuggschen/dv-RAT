using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DV.Logic.Job;

namespace DVRAT
{
    /// <summary>
    /// Jobs whose tracks or cars the Persistent Jobs mod changed. The mod may pick other tracks or cars when a job is
    /// taken, so a plan made from the job offer goes stale. It raises events for that in its ModInteraction class,
    /// which are subscribed to through reflection. Missing members switch this off with one warning in the log.
    /// </summary>
    public static class JobChanges
    {
        private static readonly ModWatch Mod = new ModWatch("PersistentJobsMod");
        private const string FeaturesTypeName = "PersistentJobsMod.ModInteraction.PersistentJobsModInteractionFeatures";
        private static readonly string[] Listeners = { "RegisterJobTracksChangedListener", "RegisterJobCarsChangedListener" };

        private static bool _listening;
        private static bool _failed;

        // Each change gets the next stamp, so a reader asks for the changes after the stamp it last saw.
        private static int _stamp;
        private static readonly Dictionary<string, int> Changed = new Dictionary<string, int>();

        public static int Stamp => _stamp;

        /// <summary>Starts listening once the mod is loaded; does nothing on later calls.</summary>
        public static void Listen()
        {
            if (_listening || _failed || !Mod.Active) return;
            _listening = true;
            var type = Mod.FindType(FeaturesTypeName);
            if (type == null)
            {
                Fail($"{FeaturesTypeName} was not found");
                return;
            }
            var handler = typeof(JobChanges).GetMethod(nameof(OnChanged), BindingFlags.NonPublic | BindingFlags.Static);
            try
            {
                foreach (string name in Listeners)
                {
                    var register = type.GetMethod(name, BindingFlags.Public | BindingFlags.Static);
                    var parameters = register?.GetParameters();
                    if (parameters == null || parameters.Length != 1 || !parameters[0].ParameterType.IsGenericType)
                    {
                        Fail($"{name} was not found");
                        return;
                    }
                    // The handlers take a Job or a tuple that starts with one.
                    var delegateType = parameters[0].ParameterType;
                    var argument = delegateType.GetGenericArguments()[0];
                    register.Invoke(null, new object[] { Delegate.CreateDelegate(delegateType, handler.MakeGenericMethod(argument)) });
                }
            }
            catch (Exception ex)
            {
                Fail($"listening to its job changes failed: {(ex.InnerException ?? ex).Message}");
                return;
            }
            RATMain.Log("Persistent Jobs found, shunting plans notice when it changes a job's tracks or cars");
        }

        /// <summary>IDs of the jobs among <paramref name="jobIds"/> changed after <paramref name="stamp"/>.</summary>
        public static List<string> ChangedAfter(int stamp, IEnumerable<string> jobIds) =>
            jobIds.Where(id => id != null && Changed.TryGetValue(id, out int changed) && changed > stamp).Distinct().ToList();

        private static void OnChanged<T>(T argument)
        {
            var job = argument as Job ?? typeof(T).GetField("Item1")?.GetValue(argument) as Job;
            if (job?.ID == null) return;
            Changed[job.ID] = ++_stamp;
        }

        private static void Fail(string reason)
        {
            _failed = true;
            RATMain.LogWarning($"Persistent Jobs: {reason}. Shunting plans won't notice its job changes.");
        }
    }
}
