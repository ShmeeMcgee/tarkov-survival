using System.Collections.Generic;
using EFT;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Rust-like chopping feedback (Claude, Nov 24): every melee hit on a tree plays a wood impact from Tarkov's own clips,
    // throws a few wood chips, and shakes the tree if it is a separate object; the last hit fells a log that tips over
    // away from the player and settles. Purely visual - the world's own trees are never moved permanently.
    internal static class HarvestFeedback
    {
        internal static int Hits, Chips, Felled, Shakes;   // QA counters

        internal static void Hit(Vector3 contact, Vector3 playerPosition, Collider collider)
        {
            Hits++;
            SurvivalFeedback.Chop(contact);
            SpawnChips(contact, (playerPosition - contact).normalized);
            var tree = TreeRoot(collider);
            if (tree != null) { (tree.GetComponent<TreeShake>() ?? tree.gameObject.AddComponent<TreeShake>()).Kick((tree.position - playerPosition).normalized); Shakes++; }
        }

        internal static void Fell(Vector3 contact, Vector3 playerPosition)
        {
            Felled++;
            if (SurvivalProfile.ActiveId != null) SurvivalEnding.Felled(SurvivalProfile.ActiveId);
            var away = contact - playerPosition; away.y = 0;
            if (away.sqrMagnitude < .01f) away = Vector3.forward;
            var log = new GameObject("Felled log");
            var body = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            Object.Destroy(body.GetComponent<Collider>());
            body.transform.SetParent(log.transform, false);
            body.transform.localScale = new Vector3(.34f, 1.9f, .34f);   // 3.8 m long log (cylinder is 2 units tall)
            body.transform.localPosition = new Vector3(0, 1.9f, 0);
            SurvivalMaterials.Apply(body.GetComponent<Renderer>(), SurfaceKind.Logs);
            var ground = contact; if (Physics.Raycast(contact + Vector3.up, Vector3.down, out var hit, 4f, LayersMaskController.PlayerCollisionsMask, QueryTriggerInteraction.Ignore)) ground = hit.point;
            log.transform.position = ground + away.normalized * .25f;
            log.AddComponent<FallingLog>().Begin(away.normalized);
            SurvivalFeedback.TreeCrack(contact);
        }

        private static Transform TreeRoot(Collider collider)
        {
            if (collider == null || collider is TerrainCollider) return null;
            Transform named = null;
            for (var node = collider.transform; node != null; node = node.parent)
            {
                if (!TreeHarvestGeometry.IsTree(node.name)) continue;
                if (node.GetComponent<LODGroup>() != null) return node;
                if (named == null) named = node;
            }
            return named;
        }

        private static void SpawnChips(Vector3 contact, Vector3 toward)
        {
            for (int i = 0; i < 5; i++)
            {
                var chip = GameObject.CreatePrimitive(PrimitiveType.Cube);
                chip.name = "Wood chip";
                chip.layer = LayerMask.NameToLayer("Ignore Raycast") >= 0 ? LayerMask.NameToLayer("Ignore Raycast") : 0;
                chip.transform.position = contact + toward * .05f + Random.insideUnitSphere * .04f;
                chip.transform.localScale = new Vector3(Random.Range(.02f, .05f), Random.Range(.008f, .018f), Random.Range(.04f, .09f));
                chip.transform.rotation = Random.rotation;
                var renderer = chip.GetComponent<Renderer>();
                var block = new MaterialPropertyBlock(); block.SetColor("_Color", Color.Lerp(new Color(.82f, .7f, .48f), new Color(.55f, .4f, .25f), Random.value)); renderer.SetPropertyBlock(block);
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                var body = chip.AddComponent<Rigidbody>();
                body.mass = .02f;
                body.velocity = (toward + Vector3.up * .8f + Random.insideUnitSphere * .6f).normalized * Random.Range(1.5f, 3.2f);
                body.angularVelocity = Random.insideUnitSphere * 18f;
                Object.Destroy(chip, Random.Range(1.2f, 2.2f));
                Chips++;
            }
        }
    }

    // A short damped sway of a tree object when it is hit; always returns to its exact original pose.
    internal sealed class TreeShake : MonoBehaviour
    {
        private Quaternion rest; private bool resting = true; private float started; private Vector3 axis;
        internal void Kick(Vector3 away)
        {
            if (resting) { rest = transform.rotation; resting = false; }
            axis = Vector3.Cross(Vector3.up, new Vector3(away.x, 0, away.z).normalized); started = Time.time; enabled = true;
        }
        private void Update()
        {
            float t = Time.time - started;
            if (t > .9f) { transform.rotation = rest; resting = true; enabled = false; return; }
            float angle = Mathf.Sin(t * 22f) * 1.6f * Mathf.Exp(-t * 4.5f);
            transform.rotation = Quaternion.AngleAxis(angle, axis) * rest;
        }
        private void OnDisable() { if (!resting) { transform.rotation = rest; resting = true; } }
    }

    // The felled log tips over (accelerating, like a falling trunk), thumps down, then sinks away after a while.
    internal sealed class FallingLog : MonoBehaviour
    {
        private Vector3 axis; private float started; private bool landed;
        internal void Begin(Vector3 away) { axis = Vector3.Cross(Vector3.up, away); started = Time.time; }
        private void Update()
        {
            float t = Time.time - started;
            float fall = Mathf.Min(88f, 88f * t * t / 1.44f);   // reaches the ground after 1.2 s
            transform.rotation = Quaternion.AngleAxis(fall, axis);
            if (!landed && fall >= 88f) { landed = true; SurvivalFeedback.WoodFall(transform.position + Quaternion.AngleAxis(fall, axis) * Vector3.up * 2f); }
            if (t > 8f) transform.position += Vector3.down * Time.deltaTime * .25f;
            if (t > 11f) Destroy(gameObject);
        }
    }
}
