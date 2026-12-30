using BepInEx;
using UnityEngine;

namespace StreetWalkers
{
    // People walking in the street: passers-by, customers who walk in from the end of the street and walk back out.
    [BepInPlugin("dss.streetwalkers", "StreetWalkers", "0.1.0")]
    public class Plugin : BaseUnityPlugin
    {
        void Awake()
        {
            Walkers.Init(Config);
            Logger.LogInfo("StreetWalkers loaded");
        }

        void Update()
        {
            Walkers.Tick();
        }
    }
}
