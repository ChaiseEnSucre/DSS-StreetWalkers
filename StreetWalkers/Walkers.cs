using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using Hshop.Characters;
using Hshop.Game;
using UnityEngine;
using UnityEngine.AI;

namespace StreetWalkers
{
    // People in the street, built like the game's own gacha passers-by (CustomerFactory.Build + HsCustomerMotion walk).
    // - passers-by walk from one end of the street to the other and never go in;
    // - new customers start at the end of the street on their side and walk to the game's spawn point, then the game takes over;
    // - leaving customers carry on to the end of the street instead of vanishing at the exit point.
    // Unity coordinates: the street runs along X (road x -30..26, z 0..4.6), the shop is at z < 0.
    public static class Walkers
    {
        public const float EndEast = -29.2f, EndWest = 25.2f;     // just in front of the two end buildings
        static readonly float[] Lanes = { 3.0f, 3.8f };            // away from the shop front and the outside queue (z ~0.8)

        public static ConfigEntry<int> passers;
        public static ConfigEntry<bool> arrive;
        static readonly List<Walker> all = new List<Walker>();
        static GameObject root;
        static float nextPasser = 3f;
        static int count;
        static System.Random rng = new System.Random();

        class Walker
        {
            public Transform t;
            public HsCustomerMotion motion;
            public Vector3 to;
            public float speed;
            public CustomerAgent hand;       // customer to give back to the game on arrival (null: destroy at the end)
            public Vector3 handOffset;
            public bool passer;
        }

        public static void Init(ConfigFile cfg)
        {
            passers = cfg.Bind("Street life", "Passers-by", 4, new ConfigDescription("How many people walk along the street at the same time (0 = none).", new AcceptableValueRange<int>(0, 10)));
            arrive = cfg.Bind("Street life", "Customers walk in", true, "Customers walk in from the end of the street and walk back there when they leave.");
            new Harmony("dss.streetwalkers").PatchAll(typeof(Walkers));
        }

        static Transform Root()
        {
            var g = ShopGame.Instance;
            if (!g) return null;
            if (!root || root.scene != g.gameObject.scene)
            {
                root = new GameObject("StreetDress_Walkers");
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root, g.gameObject.scene);
            }
            return root.transform;
        }

        static float Ground(Vector3 p)
        {
            return Physics.Raycast(new Vector3(p.x, p.y + 1.2f, p.z), Vector3.down, out var hit, 3f, ~(1 << 9), QueryTriggerInteraction.Ignore) ? hit.point.y : p.y;
        }

        public static void Tick()
        {
            float dt = Time.deltaTime;
            for (int i = all.Count - 1; i >= 0; i--)
            {
                var w = all[i];
                if (!w.t) { all.RemoveAt(i); continue; }
                var p = w.t.position; var d = w.to - p; d.y = 0;
                float step = w.speed * dt;
                if (d.magnitude <= step) { Arrive(w); all.RemoveAt(i); continue; }
                var dir = d.normalized;
                p += dir * step; p.y = Ground(p);
                w.t.position = p;
                w.t.rotation = Quaternion.RotateTowards(w.t.rotation, Quaternion.LookRotation(dir), 320f * dt);
                if (w.hand != null && w.hand.follower != null) { var f = w.hand.follower.transform; var fp = p + w.handOffset; fp.y = Ground(fp); f.position = fp; f.rotation = w.t.rotation; }
                if (w.motion) { w.motion.mode = HsCustomerMotion.Mode.Walk; w.motion.playbackSpeed = Mathf.Clamp(w.speed / 1.15f, 0.6f, 1.4f); }
            }
            SpawnPassers(dt);
        }

        static void SpawnPassers(float dt)
        {
            var g = ShopGame.Instance;
            if (!g || passers.Value <= 0 || !ShopNavMesh.Built) return;
            nextPasser -= dt;
            if (nextPasser > 0) return;
            nextPasser = 4f + (float)rng.NextDouble() * 8f;
            int n = 0; foreach (var w in all) if (w.passer) n++;
            if (n >= passers.Value) return;
            var parent = Root(); if (!parent) return;
            bool east = rng.NextDouble() < 0.5;                 // east-bound or west-bound, one lane each way
            float z = Lanes[east ? 0 : 1] + (float)(rng.NextDouble() - 0.5) * 0.3f;
            var from = new Vector3(east ? EndWest : EndEast, 0, z);
            var to = new Vector3(east ? EndEast : EndWest, 0, z);
            int seed = g.state.seed * 9173 + g.state.Day * 577 + ++count;
            var go = new GameObject($"StreetPasser_{seed}");
            go.transform.SetParent(parent, false);
            from.y = Ground(from); go.transform.position = from;
            go.transform.rotation = Quaternion.LookRotation(to - from);
            HsCustomerMotion motion = null;
            try
            {
                var a = g.state.tuning.PickArchetype(seed, out var sex);
                var model = HsCharacterCatalog.Load() != null ? CustomerFactory.Build(seed, go.transform, a, sex) : null;
                if (!model) { Object.Destroy(go); return; }
                model.transform.localPosition = Vector3.zero; model.transform.localRotation = Quaternion.identity;
                motion = model.GetComponentInChildren<HsCustomerMotion>();
                if (motion) motion.moveRoot = false;
                var visual = model.GetComponentInChildren<CustomerVisual>(); if (visual) visual.autoBrowse = false;
            }
            catch (System.Exception e) { Debug.LogWarning("StreetWalkers passer: " + e.Message); Object.Destroy(go); return; }
            all.Add(new Walker { t = go.transform, motion = motion, to = to, speed = 1.1f + (float)rng.NextDouble() * 0.3f, passer = true });
        }

        static void Arrive(Walker w)
        {
            if (w.hand == null) { if (w.t) Object.Destroy(w.t.gameObject); return; }
            Release(w.hand);
            if (w.hand.follower != null) Release(w.hand.follower);
        }

        static void Release(CustomerAgent c)
        {
            if (!c) return;
            var tr = Traverse.Create(c);
            var agent = tr.Field("agent").GetValue<NavMeshAgent>();
            if (agent) { agent.enabled = true; agent.Warp(c.transform.position); }
            c.enabled = true;
            if (c.state == CustomerAgent.State.Outside) tr.Method("Go", new[] { typeof(Vector3) }).GetValue(tr.Field("outsideSpot").GetValue<Vector3>());
        }

        static void Hold(CustomerAgent c)
        {
            var agent = Traverse.Create(c).Field("agent").GetValue<NavMeshAgent>();
            if (agent) agent.enabled = false;
            c.enabled = false;
        }

        // New customers: start at the end of the street on their side.
        [HarmonyPostfix, HarmonyPatch(typeof(ShopGame), nameof(ShopGame.SpawnCustomer))]
        static void AfterSpawn(CustomerAgent __result)
        {
            if (!arrive.Value || !__result || __result.leader != null) return;
            var parent = Root(); if (!parent) return;
            var c = __result;
            var target = c.transform.position;
            float endX = target.x > -2.5f ? EndWest : EndEast;      // the game spawns at x = 5 or x = -10
            var from = new Vector3(endX, target.y, target.z);
            from.y = Ground(from);
            Hold(c);
            var off = Vector3.zero;
            if (c.follower) { off = c.follower.transform.position - target; Hold(c.follower); }
            c.transform.position = from;
            c.transform.rotation = Quaternion.LookRotation(target - from);
            var motion = Traverse.Create(c).Field("motion").GetValue<HsCustomerMotion>();
            var nav = Traverse.Create(c).Field("agent").GetValue<NavMeshAgent>();
            float speed = nav ? nav.speed : 1.2f;
            all.Add(new Walker { t = c.transform, motion = motion, to = target, speed = speed, hand = c, handOffset = off });
        }

        // Leaving customers: carry on to the end of the street instead of vanishing at the exit point.
        [HarmonyPrefix, HarmonyPatch(typeof(CustomerAgent), "Finish")]
        static void BeforeFinish(CustomerAgent __instance)
        {
            if (!arrive.Value || !__instance || __instance.state != CustomerAgent.State.Leave) return;
            var tr = Traverse.Create(__instance);
            var exit = tr.Field("exitPoint").GetValue<Vector3>();
            var p = __instance.transform.position;
            if (p.z < 0.3f || (p - exit).sqrMagnitude > 2.5f * 2.5f) return;   // only out in the street, at the exit point
            var model = tr.Field("model").GetValue<GameObject>();
            var parent = Root();
            if (!model || !parent) return;
            var nav = tr.Field("agent").GetValue<NavMeshAgent>();
            var go = new GameObject("StreetLeaver");
            go.transform.SetParent(parent, false);
            go.transform.SetPositionAndRotation(p, __instance.transform.rotation);
            model.transform.SetParent(go.transform, true);
            tr.Field("model").SetValue(null);
            var to = new Vector3(p.x > -2.5f ? EndWest : EndEast, p.y, p.z);
            all.Add(new Walker { t = go.transform, motion = model.GetComponentInChildren<HsCustomerMotion>(), to = to, speed = nav ? Mathf.Max(nav.speed, 1f) : 1.2f });
        }
    }
}
