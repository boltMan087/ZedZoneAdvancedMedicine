using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using AdvancedMedicine.Core;
using AdvancedMedicine.Damage;
using AdvancedMedicine.Trauma;

namespace AdvancedMedicine.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    public static int Main(string[] args)
    {
        if (args is ["--api-read-baseline"])
        {
            ApiReadChecks.Measure();
            return 0;
        }
        Run("ApiPublicationAndWorldLifetime", ApiReadChecks.Verify);
        Run("ApiMedkitQuoteAndExecutor", ApiMedkitChecks.Verify);
        Run("ApiMedkitSlotRecord", ApiMedkitSlotRecordChecks.Verify);
        Run("HeavyBleedAndFractureChances", TestHeavyBleedAndFractureChances);
        Run("VitalHpCap", TestVitalHpCap);
        Run("CriticalInjuryLifecycle", TestCriticalInjuryLifecycle);
        Run("CriticalPersistenceCompatibility", TestCriticalPersistenceCompatibility);
        Run("RollRestrictions", TestRollRestrictions);
        Run("MedicalLootBudgets", TestMedicalLootBudgets);
        Run("MedicalLootPoolsAndResources", TestMedicalLootPoolsAndResources);
        Run("OverflowShare", TestOverflowShare);
        Run("BloodStagesAndBleedMultiplier", TestBloodStagesAndBleedMultiplier);
        Run("FractureModifiersAndPainkiller", TestFractureModifiersAndPainkiller);
        Run("MedkitAllocationAndPartPriority", TestMedkitAllocationAndPartPriority);
        Run("OrderedMedkitTreatment", TestOrderedMedkitTreatment);
        Run("DamageKindEncodingRoundtrip", TestDamageKindEncodingRoundtrip);
        Run("UnknownDamageTagCollisions", TestUnknownDamageTagCollisions);
        Run("NumericAssertionsRejectNonFinite", TestNumericAssertionsRejectNonFinite);
        Run("CoopEscrowAcrossWorldsAndPatients", TestCoopEscrowAcrossWorldsAndPatients);
        Run("CoopReceiptReplayAndReload", TestCoopReceiptReplayAndReload);
        Run("CoopLegacyJournalMigration", TestCoopLegacyJournalMigration);
        Run("CoopReceiptValidation", TestCoopReceiptValidation);
        Run("CharacterTraumaSerializationAndVersion", TestCharacterTraumaSerialization);
        Run("CharacterTraumaFractionalTimers", TestCharacterTraumaFractionalTimers);
        Run("CharacterTraumaInvalidStates", TestCharacterTraumaInvalidStates);
        Run("DataAndLocalizationFiles", TestDataAndLocalizationFiles);
        Run("MedicalItemOverridesFallback", TestMedicalItemOverridesFallback);

        Console.WriteLine($"Tests: {_passed} passed, {_failed} failed.");
        return _failed == 0 ? 0 : 1;
    }

    private static void Run(string name, Action body)
    {
        try
        {
            body();
            _passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"[FAIL] {name}: {ex.Message}");
        }
    }

    private static void Assert(bool cond, string message)
    {
        if (!cond) throw new InvalidOperationException(message);
    }

    private static void AssertNear(float actual, float expected, float eps = 0.0005f, string label = "")
    {
        if (!float.IsFinite(actual) || !float.IsFinite(expected) || !float.IsFinite(eps) || eps < 0f ||
            Math.Abs(actual - expected) > eps)
            throw new InvalidOperationException($"{label} expected {expected}, got {actual}");
    }

    private static void TestNumericAssertionsRejectNonFinite()
    {
        foreach (var sample in new[] { (float.NaN, 1f, .001f), (float.PositiveInfinity, 1f, .001f),
            (1f, float.NaN, .001f), (1f, 1f, float.NaN), (1f, 1f, -1f),
            (float.PositiveInfinity, float.PositiveInfinity, .001f) })
        {
            bool rejected = false;
            try { AssertNear(sample.Item1, sample.Item2, sample.Item3); }
            catch (InvalidOperationException) { rejected = true; }
            Assert(rejected, "non-finite numbers and invalid tolerances must fail");
        }
    }

    private static void TestUnknownDamageTagCollisions()
    {
        for (int low = 0; low < 256; low++)
        {
            float original = BitConverter.Int32BitsToSingle(0x42160000 | low);
            foreach (int invalidKind in new[] { 0, -1, 6 })
            {
                float encoded = PureLogic.EncodeDamageKind(original, invalidKind, 5);
                Assert(!PureLogic.TryDecodeDamageKind(encoded, 5, out _), "Unknown must never decode as a known kind");
                AssertNear(encoded, original, .001f, "Unknown damage magnitude");
            }
        }
    }

    private static void TestCoopEscrowAcrossWorldsAndPatients()
    {
        var journal = new CoopJournal();
        var old = journal.Create("world-A", "patient-A", 3, new byte[] { 1, 2 }, 125);
        journal.Add(old);
        Assert(journal.HasPending("world-A", "patient-A"), "original patient must remain reserved");
        Assert(!journal.HasPending("world-B", "patient-A"), "world switch must not block new treatment");
        Assert(!journal.HasPending("world-A", "patient-B"), "absent patient must not block other patients");
        var next = journal.Create("world-B", "patient-A", 2, new byte[] { 3 }, null);
        journal.Add(next);
        var loaded = CoopJournal.Deserialize(journal.Serialize());
        Assert(loaded.PendingOperations.Count == 2 && loaded.Find(old.Operation).Item.SequenceEqual(old.Item),
            "save/load must retain both actual escrow payloads");
        loaded.Remove(next.Operation);
        Assert(loaded.Find(old.Operation) != null && !loaded.HasPending("world-B"),
            "settling a new world must not discard the original reservation");
    }

    private static void TestCoopReceiptReplayAndReload()
    {
        var journal = new CoopJournal();
        var first = new CoopJournal.TreatmentReceipt(Guid.NewGuid(), 9, true, false, 105);
        var second = new CoopJournal.TreatmentReceipt(Guid.NewGuid(), 10, true, true, null);
        journal.RecordReceipt("world", "medic", first);
        journal.RecordReceipt("world", "medic", second);
        string file = Path.Combine(Path.GetTempPath(), "advmed-journal-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(file, journal.Serialize());
            var reloaded = CoopJournal.Deserialize(File.ReadAllText(file));
            Assert(reloaded.TryGetReceipt("world", "medic", first.Operation, out var receipt) && receipt == first,
                "an older retry after newer treatment and restart must return the original receipt");
            Assert(!reloaded.TryGetReceipt("other-world", "medic", first.Operation, out _), "receipt must be scoped to its world");
            Assert(!reloaded.TryGetReceipt("world", "other-medic", first.Operation, out _), "receipt must be scoped to its medic");
            Assert(!reloaded.UnresolvedLegacyReplay("medic", 1, false), "new operation after a rolled-back sequence must not deadlock");
        }
        finally { File.Delete(file); }
    }

    private static void TestCoopLegacyJournalMigration()
    {
        var pending = new CoopJournal.Reservation(Guid.NewGuid(), 7, "old-world", "patient", 3, new byte[] { 8, 9 }, 125);
        var receipt = new CoopJournal.TreatmentReceipt(Guid.NewGuid(), 12, true, true, null);
        string old = JsonSerializer.Serialize(new { Sequence = 7, Pending = pending,
            Received = new Dictionary<string, CoopJournal.TreatmentReceipt> { ["medic"] = receipt } });
        var migrated = CoopJournal.Deserialize(old);
        Assert(migrated.Pending == null && migrated.Find(pending.Operation).Legacy, "legacy escrow must migrate without losing its payload");
        Assert(migrated.TryGetReceipt("old-world", "medic", receipt.Operation, out var found) && found == receipt,
            "legacy last receipt must remain retrievable");
        Assert(migrated.UnresolvedLegacyReplay("medic", 11, true), "unprovable old replay must never apply again");
        Assert(!migrated.UnresolvedLegacyReplay("medic", 11, false), "fresh operations have independent IDs");
        Assert(CoopJournal.Deserialize(migrated.Serialize()).PendingOperations.Count == 1, "migration must be idempotent");
    }

    private static void TestCoopReceiptValidation()
    {
        var journal = new CoopJournal();
        var pending = journal.Create("world", "patient", 3, new byte[] { 1 }, 125);
        journal.Add(pending);
        var good = new CoopJournal.TreatmentReceipt(pending.Operation, pending.Sequence, true, false, 105);
        foreach (var bad in new[] { good with { Sequence = 9 }, good with { Points = 126 },
            good with { Points = -1 }, good with { Consumed = true }, good with { Used = false },
            good with { Operation = Guid.NewGuid() } })
            Assert(!journal.AcceptReceipt("world", "patient", pending.Operation, bad), "invalid receipt must preserve escrow");
        Assert(!journal.AcceptReceipt("wrong-world", "patient", pending.Operation, good), "cross-world response rejected");
        Assert(!journal.AcceptReceipt("world", "wrong-patient", pending.Operation, good), "wrong patient rejected");
        Assert(journal.AcceptReceipt("world", "patient", pending.Operation, good), "valid medkit receipt accepted");
        Assert(!journal.AcceptReceipt("world", "patient", pending.Operation, good with { Points = 104 }), "acknowledged result immutable");
        Assert(CoopJournal.Deserialize(journal.Serialize()).Find(pending.Operation).Receipt == good,
            "acknowledged but unreturned kit survives reload");
        foreach (string invalid in new[] { "null", "{\"Version\":99}", "{\"PendingOperations\":null}",
            "{\"Received\":null}", "{broken" })
        {
            bool rejected = false;
            try { CoopJournal.Deserialize(invalid); }
            catch (JsonException) { rejected = true; }
            Assert(rejected, "invalid journal must be rejected rather than replaced with empty escrow");
        }
    }

    private static void TestHeavyBleedAndFractureChances()
    {
        // Below threshold -> 0
        AssertNear(PureLogic.ComputeHeavyBleedChance(0.30f, 0.35f, 1f, 0.15f, 0.60f, 1f, 0f), 0f, label: "bleed below threshold");
        // Explosion reduced threshold scale (0.35 * 0.3 = 0.105)
        float expBleed = PureLogic.ComputeHeavyBleedChance(0.15f, 0.35f, 0.3f, 0.25f, 0.40f, 0.35f, 0f);
        AssertNear(expBleed, (0.25f + 0.40f * 0.15f) * 0.35f, label: "explosion bleed");
        // Bleed resist clamps at 1
        AssertNear(PureLogic.ComputeHeavyBleedChance(0.50f, 0.35f, 1f, 0.20f, 0.50f, 1f, 1.2f), 0f, label: "bleed resist >= 1");

        // Non-limb cannot fracture
        AssertNear(PureLogic.ComputeFractureChance(false, 0.90f, 0.50f, 1f, 0.20f, 0.80f, 1f, 0f, 1f), 0f, label: "non-limb fracture");
        // Below fracture threshold -> 0
        AssertNear(PureLogic.ComputeFractureChance(true, 0.49f, 0.50f, 1f, 0.20f, 0.80f, 1f, 0f, 1f), 0f, label: "limb below threshold");
        // Limb above threshold with trait multiplier
        float fx = PureLogic.ComputeFractureChance(true, 0.60f, 0.50f, 1f, 0.10f, 0.60f, 1f, 0.25f, 1.5f);
        AssertNear(fx, (0.10f + 0.60f * 0.60f) * 0.75f * 1.5f, label: "limb fracture");
    }

    private static void TestCriticalInjuryLifecycle()
    {
        bool critical = CriticalRules.Update(false, 0f, false, 134f, 10f);
        Assert(critical, "zero vital HP must enter critical state");
        Assert(CriticalRules.Update(critical, 1f, true, 134f, 10f), "one point cannot stabilize");
        Assert(CriticalRules.Update(critical, 13f, true, 134f, 10f), "below 10% stays critical");
        Assert(CriticalRules.Update(critical, 100f, false, 134f, 10f), "passive healing and bandaging cannot stabilize");
        Assert(!CriticalRules.Update(critical, 13.4f, true, 134f, 10f), "medkit at threshold stabilizes");
        Assert(!CriticalRules.Update(false, 12f, false, 134f, 10f), "low HP alone is not a new zero injury");
        AssertNear(CriticalRules.Drain(1000f, .25f, 1f, true), 2.5f, label: "combined drain");
        AssertNear(CriticalRules.Drain(1000f, .25f, .02f, true) * 50f, 2.5f, label: "frame independent drain");
        AssertNear(CriticalRules.Drain(1000f, .25f, 5f, false), 0f, label: "stabilized drain");
        Assert(CriticalRules.AllDestroyed(new float[] { 0, 0, 0, 0, 0, .9f }), "all destroyed collapse");
        Assert(!CriticalRules.AllDestroyed(new float[] { 0, 1, 0, 0, 0, 0 }), "one surviving part prevents collapse");
        Assert(!CriticalRules.AllDestroyed(new float[] { 0, 0, 0, 0, 0, float.NaN }), "missing part is not evidence of collapse");
        // A small kit stops bleeding and restores one point: the vital injury must remain critical.
        var small = PureLogic.AllocateMedkitPoints(51, true, false, 14f);
        Assert(small.CuredHeavy && small.HealedHp == 1, "small kit allocation");
        Assert(CriticalRules.Update(true, small.HealedHp, true, 134f, 10f), "stopping blood is not stabilization");
        var enough = PureLogic.AllocateMedkitPoints(64, true, false, 13.4f);
        Assert(!CriticalRules.Update(true, enough.HealedHp, true, 134f, 10f), "sufficient kit stabilizes");
    }

    private static void TestCriticalPersistenceCompatibility()
    {
        var state = new CharacterTrauma();
        state.SetCritical(CharacterTrauma.Head, true);
        state.SetCritical(CharacterTrauma.Torso, true);
        var loaded = new CharacterTrauma();
        Assert(loaded.Deserialize(state.Serialize()) && loaded.Critical, "critical survives save/load");
        loaded.SetHeavyBleed(CharacterTrauma.Torso, false);
        Assert(loaded.Critical, "hemostatic treatment must not clear critical flags");
        loaded.SetCritical(CharacterTrauma.Head, false);
        Assert(loaded.Critical, "second vital part must still require treatment");
        loaded.SetCritical(CharacterTrauma.Torso, false);
        Assert(!loaded.Critical, "both treated parts resolve critical state");
        string legacy = "1|1,0,0,0,0/0,0,0,0,0/0,0,0,0,0/0,0,0,0,0/0,0,0,0,0/0,0,0,0,0|0";
        Assert(loaded.Deserialize(legacy) && loaded.Parts[0].HeavyBleed && !loaded.Critical, "v1 migration");
        Assert(!loaded.Deserialize(state.Serialize().Replace("0,0,0,0,0,0", "0,0,0,0,0,1")), "critical limb flag rejected");
        state.Reset();
        Assert(!state.Critical && !state.Any, "full recovery resets critical flags");
    }

    private static void TestRollRestrictions()
    {
        Assert(RollRules.BlockedBy(false, false, false, false, false, false) == RollBlockReason.None, "healthy roll");
        Assert(RollRules.BlockedBy(false, false, false, false, true, false) == RollBlockReason.Fracture, "fractured leg");
        Assert(RollRules.BlockedBy(false, false, false, false, true, true) == RollBlockReason.None, "painkiller permits fractured leg roll");
        foreach (bool analgesia in new[] { false, true })
        {
            Assert(RollRules.BlockedBy(false, false, false, true, true, analgesia) == RollBlockReason.DestroyedLeg, "destroyed leg cannot be bypassed with analgesia");
            Assert(RollRules.BlockedBy(false, true, false, false, false, analgesia) == RollBlockReason.Critical, "critical injury cannot be bypassed");
            Assert(RollRules.BlockedBy(false, false, true, false, false, analgesia) == RollBlockReason.Shock, "shock cannot be bypassed");
            Assert(RollRules.BlockedBy(true, false, false, false, false, analgesia) == RollBlockReason.Downed, "downed roll");
        }
        Assert(RollRules.BlockedBy(false, false, false, false, false, true) == RollBlockReason.None, "healthy after recovery");
    }

    private static void TestMedicalLootBudgets()
    {
        foreach (var entry in new[] { (MedicalSource.Bandit, 3500), (MedicalSource.Survivor, 2500),
            (MedicalSource.OrdinaryZombie, 100), (MedicalSource.MedicZombie, 1200),
            (MedicalSource.MilitaryZombie, 800), (MedicalSource.Container, 2000) })
        {
            int count = 0;
            for (int i = 0; i < 10000; i++) if ((i + .5f) / 10000f < LootRules.Chance(entry.Item1)) count++;
            Assert(count == entry.Item2, $"medical budget for {entry.Item1}: {count}");
        }
        AssertNear(LootRules.Chance(MedicalSource.OrdinaryZombie, 0f), 0f);
        AssertNear(LootRules.Chance(MedicalSource.MedicZombie, 2f), .24f);
        AssertNear(LootRules.Chance(MedicalSource.MilitaryZombie, -2f), 0f);
        AssertNear(LootRules.Chance(MedicalSource.MedicZombie, 100f), 1f);
        Assert(LootRules.ZombieSource("Infected", "zombie_normal") == MedicalSource.OrdinaryZombie, "ordinary infected classification");
        Assert(LootRules.ZombieSource("Spitter", "zombie_01") == MedicalSource.OrdinaryZombie, "special combat ability is not medical role");
        Assert(LootRules.ZombieSource("Infected", "zombie_nurse_01") == MedicalSource.MedicZombie, "explicit medical role");
        Assert(LootRules.ZombieSource("Military Medic", "") == MedicalSource.MilitaryZombie, "military profile takes precedence");
        Assert(LootRules.ZombieSource(null, null) == MedicalSource.OrdinaryZombie, "unknown role is conservative");
        Assert(LootRules.ZombieSource("Armyworm", "paramedicinal") == MedicalSource.OrdinaryZombie, "no accidental substring classification");
    }

    private static void TestMedicalLootPoolsAndResources()
    {
        foreach (MedicalSource source in Enum.GetValues<MedicalSource>())
        {
            int army = 0;
            for (int i = 0; i < 10000; i++)
            {
                int id = LootRules.Pick(source, (i + .5f) / 10000f);
                Assert(id == 220 || id == 221 || id == 222 || id >= 777001 && id <= 777010, "known item ID");
                if (id == 777004) army++;
                if (source == MedicalSource.OrdinaryZombie)
                    Assert(id is 220 or 777006 or 777007, "ordinary zombies cannot drop medkits/morphine");
                Assert(id != 777009, "improved medkit is craft-only");
            }
            Assert(army == (source is MedicalSource.MilitaryZombie or MedicalSource.MilitaryContainer ? 200 : 0),
                $"army medkit must be military-only, 2% conditional share: {source}={army}");
        }
        foreach (int capacity in new[] { 60, 100, 150, 180, 400 })
        {
            for (int i = 0; i <= 1000; i++)
            {
                int points = LootRules.FoundPoints(capacity, i / 1000f);
                Assert(points >= Math.Ceiling(capacity * .25) && points <= Math.Floor(capacity * .60), "found kit resource limits");
            }
            AssertNear(LootRules.FoundPoints(capacity, 0), (float)Math.Ceiling(capacity * .25));
            AssertNear(LootRules.FoundPoints(capacity, 1), (float)Math.Floor(capacity * .60));
        }
    }

    private static void TestVitalHpCap()
    {
        // 100% cap -> disabled
        Assert(!PureLogic.CapVitalHp(100f, 0f, 100f, 100f, out float hp100), "100% cap should not apply");
        AssertNear(hp100, 0f, label: "uncapped hp");

        // Already dead (< 1f) -> disabled
        Assert(!PureLogic.CapVitalHp(0.5f, 0f, 100f, 45f, out _), "already below DeadHp");

        // 45% cap from 100 -> floor 55
        Assert(PureLogic.CapVitalHp(100f, 10f, 100f, 45f, out float capped), "45% cap should apply");
        AssertNear(capped, 55f, label: "capped vital hp");

        // Small hit above floor -> not capped
        Assert(!PureLogic.CapVitalHp(100f, 80f, 100f, 45f, out _), "small hit should not cap");
    }

    private static void TestOverflowShare()
    {
        AssertNear(PureLogic.ComputeOverflowShare(0f, 0.7f, 0f, 4), 0f, label: "zero drop");
        AssertNear(PureLogic.ComputeOverflowShare(40f, 0.7f, 0f, 0), 0f, label: "no alive parts");
        float share = PureLogic.ComputeOverflowShare(100f, 0.7f, 0.2f, 4);
        AssertNear(share, 100f * 0.7f * 0.8f / 4f, label: "overflow share");
    }

    private static void TestBloodStagesAndBleedMultiplier()
    {
        Assert(PureLogic.ResolveBloodStage(4500f, 5000f, 0.8f, 0.65f, 0.5f) == 0, "Normal stage");
        Assert(PureLogic.ResolveBloodStage(3900f, 5000f, 0.8f, 0.65f, 0.5f) == 1, "Light stage");
        Assert(PureLogic.ResolveBloodStage(3000f, 5000f, 0.8f, 0.65f, 0.5f) == 2, "Medium stage");
        Assert(PureLogic.ResolveBloodStage(2000f, 5000f, 0.8f, 0.65f, 0.5f) == 3, "Shock stage");
        Assert(PureLogic.ResolveBloodStage(2000f, 0f, 0.8f, 0.65f, 0.5f) == 0, "Zero maxBlood safe");

        AssertNear(PureLogic.ComputeBleedMultiplier(0.4f, 1.2f), 0.8f * 1.2f, label: "bleed mult");
    }

    private static void TestFractureModifiersAndPainkiller()
    {
        float strength = PureLogic.ComputePenaltyStrength(0.25f, hasPanicTrait: true);
        AssertNear(strength, 0.75f * 1.3f, label: "penalty strength");

        AssertNear(PureLogic.ComputeFractureSpeedMult(1, 0.75f, 0.55f, 1f, suppressed: true), 1f, label: "suppressed speed");
        AssertNear(PureLogic.ComputeFractureSpeedMult(1, 0.75f, 0.55f, 1f, suppressed: false), 0.75f, label: "1 leg speed");
        AssertNear(PureLogic.ComputeFractureSpeedMult(2, 0.75f, 0.55f, 2f, suppressed: false), 0.2f, label: "min clamped speed");

        AssertNear(PureLogic.ComputeFractureAimAdd(2, 0.75f, 1f, suppressed: false), 1.5f, label: "2 arms aim");
        AssertNear(PureLogic.ComputeFractureAimAdd(2, 0.75f, 1f, suppressed: true), 0.45f, label: "suppressed arms aim");

        AssertNear(PureLogic.ComputePainkillerSeconds(5f, 0.2f), 360f, label: "painkiller seconds");
        AssertNear(PureLogic.ComputeNaturalHealSeconds(20f, 1f), 600f, label: "natural heal seconds");
    }

    private static void TestMedkitAllocationAndPartPriority()
    {
        // An overlapping vanilla bleed shares the heavy wound's treatment cost.
        var r1 = PureLogic.AllocateMedkitPoints(100, true, true, 14.2f);
        Assert(r1.CuredHeavy && !r1.CuredLight && r1.HealedHp == 15 && r1.PointsLeft == 35, "heavy treatment charged once");

        var r2 = PureLogic.AllocateMedkitPoints(40, true, true, 30f);
        Assert(!r2.CuredHeavy && !r2.CuredLight && r2.HealedHp == 30 && r2.PointsLeft == 10, "heavy never downgrades to light");

        // Insufficient even for light(25): still heals HP
        var r3 = PureLogic.AllocateMedkitPoints(20, false, true, 50f);
        Assert(!r3.CuredLight && r3.HealedHp == 20 && r3.PointsLeft == 0, "hp-only fallback alloc");

        var light = PureLogic.AllocateMedkitPoints(60, false, true, 10f);
        Assert(light.CuredLight && light.HealedHp == 10 && light.PointsLeft == 25, "ordinary bleed and HP");
        var treated = PureLogic.AllocateMedkitPoints(60, false, false, 10f);
        Assert(!treated.CuredHeavy && !treated.CuredLight && treated.HealedHp == 10 && treated.PointsLeft == 50, "HP after bleeding stops");

        // Priority: heavy bleed < light bleed < damaged vital < damaged limb
        float sHeavy = PureLogic.PartPriorityScore(true, false, 100f, 100f, false);
        float sLight = PureLogic.PartPriorityScore(false, true, 100f, 100f, false);
        float sVital = PureLogic.PartPriorityScore(false, false, 50f, 100f, true);
        float sLimb = PureLogic.PartPriorityScore(false, false, 50f, 100f, false);
        Assert(sHeavy < sLight && sLight < sVital && sVital < sLimb, "part priority ordering");
        Assert(sHeavy == PureLogic.PartPriorityScore(true, true, 100f, 100f, false), "bleeding priority does not stack");
    }

    private static void TestOrderedMedkitTreatment()
    {
        MedkitTreatment.Wound[] wounds =
        {
            new(0, 0, 100, HeavyBleed: true, LightBleed: true, Critical: true),
            new(2, 97.5f, 100, HeavyBleed: false, LightBleed: true, Critical: false),
        };
        Span<MedkitTreatment.Step> steps = stackalloc MedkitTreatment.Step[wounds.Length];
        var (remaining, count) = MedkitTreatment.Plan(wounds, steps, 100, 20);
        Assert(remaining == 2 && count == 2, "shared part order and one exact charge total");
        Assert(steps[0].CuredHeavy && !steps[0].CuredLight && steps[0].WasCritical && !steps[0].RemainsCritical,
            "overlapping bleeding spends only the heavy cost and heals to the critical threshold");
        AssertNear(steps[0].ResultHp, 20);
        Assert(steps[1].CuredLight && steps[1].HealPoints == 3, "fractional missing HP rounds the charge up");
        AssertNear(steps[1].ResultHp, 100);

        (remaining, count) = MedkitTreatment.Plan(wounds, steps, 69, 20);
        Assert(remaining == 0 && count == 1 && steps[0].RemainsCritical, "exhaustion leaves later wounds untouched");
        AssertNear(steps[0].ResultHp, 19);
        AssertNear(wounds[0].Hp, 0, label: "planning does not mutate the input");
        (remaining, count) = MedkitTreatment.Plan(wounds, steps, 0, 20);
        Assert(remaining == 0 && count == 0, "empty medkit produces no steps");

        wounds[0] = new(0, 99.5f, 100, HeavyBleed: false, LightBleed: false, Critical: false);
        (remaining, count) = MedkitTreatment.Plan(wounds.AsSpan(0, 1), steps, 50, 20);
        Assert(remaining == 50 && count == 1 && steps[0].HealPoints == 0, "sub-point wound has no effect or cost");
    }

    private static void TestDamageKindEncodingRoundtrip()
    {
        foreach (DamageKind kind in Enum.GetValues<DamageKind>())
        {
            if (kind == DamageKind.Unknown) continue;
            float encoded = PureLogic.EncodeDamageKind(37.5f, (int)kind, (int)DamageKind.Fall);
            Assert(Math.Abs(encoded - 37.5f) < 0.01f, $"damage magnitude drifted for {kind}");
            Assert(PureLogic.TryDecodeDamageKind(encoded, (int)DamageKind.Fall, out int decoded), $"decode failed for {kind}");
            Assert(decoded == (int)kind, $"expected {kind}, got {decoded}");
        }

        Assert(PureLogic.EncodeDamageKind(0f, (int)DamageKind.Gunshot, (int)DamageKind.Fall) == 0f, "zero unchanged");
        Assert(float.IsNaN(PureLogic.EncodeDamageKind(float.NaN, (int)DamageKind.Gunshot, (int)DamageKind.Fall)), "NaN unchanged");
        Assert(float.IsInfinity(PureLogic.EncodeDamageKind(float.PositiveInfinity, (int)DamageKind.Gunshot, (int)DamageKind.Fall)), "Inf unchanged");
        Assert(!PureLogic.TryDecodeDamageKind(float.NaN, (int)DamageKind.Fall, out _), "NaN decode false");
    }

    private static void TestCharacterTraumaSerialization()
    {
        var st = new CharacterTrauma();
        int v0 = st.Version;
        st.SetHeavyBleed(CharacterTrauma.Torso, true);
        st.SetFracture(CharacterTrauma.LLeg, true, 420f);
        st.SetTourniquet(CharacterTrauma.RArm, true);
        st.SetSplinted(CharacterTrauma.RLeg, true);
        st.SetPainkiller(125f);
        Assert(st.Version > v0, "version must increment on mutations");

        string serialized = st.Serialize();
        var loaded = new CharacterTrauma();
        Assert(loaded.Deserialize(serialized), "deserialize must succeed");
        Assert(loaded.Parts[CharacterTrauma.Torso].HeavyBleed, "torso heavy bleed");
        Assert(loaded.Parts[CharacterTrauma.LLeg].Fracture && Math.Abs(loaded.Parts[CharacterTrauma.LLeg].FractureHealLeft - 420f) < 1f, "lleg fracture");
        Assert(loaded.Parts[CharacterTrauma.RArm].Tourniquet, "rarm tourniquet");
        Assert(loaded.Parts[CharacterTrauma.RLeg].Splinted, "rleg splinted");
        Assert(Math.Abs(loaded.PainkillerLeft - 125f) < 1f, "painkiller left");

        Assert(!loaded.Deserialize("invalid"), "bad format returns false");
        Assert(!loaded.Any, "bad format resets state");
    }

    private static void TestCharacterTraumaFractionalTimers()
    {
        var original = new CharacterTrauma();
        original.SetFracture(CharacterTrauma.LLeg, true, 0.5f);
        original.SetFracture(CharacterTrauma.RLeg, true, 0f);
        original.SetPainkiller(0.25f);
        var loaded = new CharacterTrauma();
        Assert(loaded.Deserialize(original.Serialize()), "fractional timers must load");
        AssertNear(loaded.Parts[CharacterTrauma.LLeg].FractureHealLeft, 0.5f, label: "healing fracture timer");
        Assert(loaded.Parts[CharacterTrauma.LLeg].FractureHealLeft > 0f, "healing fracture must retain a running timer");
        Assert(loaded.Parts[CharacterTrauma.RLeg].Fracture, "permanent fracture flag must survive");
        AssertNear(loaded.Parts[CharacterTrauma.RLeg].FractureHealLeft, 0f, label: "permanent fracture timer");
        AssertNear(loaded.PainkillerLeft, 0.25f, label: "painkiller timer");

        loaded.WasDowned = true;
        loaded.Reset();
        Assert(!loaded.WasDowned, "reset must clear previous character's downed state");
    }

    private static void TestCharacterTraumaInvalidStates()
    {
        var original = new CharacterTrauma();
        original.SetHeavyBleed(CharacterTrauma.Head, true);
        original.SetFracture(CharacterTrauma.LLeg, true, 420f);
        string valid = original.Serialize();
        var invalid = new List<string>
        {
            "1||0",
            valid + "|extra",
            valid.Replace("420", "NaN"),
            valid.Replace("420", "Infinity"),
            valid.Replace("420", "-1"),
            valid.Substring(0, valid.LastIndexOf('|') + 1) + "Infinity",
            valid.Substring(0, valid.LastIndexOf('|') + 1) + "-1",
            "1|2" + valid.Substring(3),
            valid.Replace("1,0,0,0,0", "1,0,0,0"),
        };
        var loaded = new CharacterTrauma();
        foreach (string value in invalid)
        {
            Assert(loaded.Deserialize(valid), "legacy integer format must load");
            Assert(!loaded.Deserialize(value), $"invalid state accepted: {value}");
            Assert(!loaded.Any && loaded.PainkillerLeft == 0f, "rejected state must leave no partial effects");
        }
    }

    private static string FindRepoRoot()
    {
        string dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
        {
            if (File.Exists(Path.Combine(dir, "data", "items.json")))
                return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }
        dir = Directory.GetCurrentDirectory();
        for (int i = 0; i < 6 && !string.IsNullOrEmpty(dir); i++)
        {
            if (File.Exists(Path.Combine(dir, "data", "items.json")))
                return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }
        throw new DirectoryNotFoundException("Could not locate repo root containing data/items.json");
    }

    private static void TestMedicalItemOverridesFallback()
    {
        string embedded = File.ReadAllText(Path.Combine(FindRepoRoot(), "data", "items.json"));
        var warnings = new List<string>();
        bool HasTemplate(MedicalItemCatalog.Definition item) => item.BaseItemId is 220 or 221 or 223;
        var catalogue = MedicalItemCatalog.Load(embedded, """
            [
              {"id": 221, "Capacity": 175},
              {"Id": 777003, "Capacity": "invalid"},
              {"Id": 777004, "BaseItemId": 989000},
              {"Id": 777009, "Recipe": [{"Id": 777008, "Count": -1}]},
              {"Id": 777099, "Kind": "Splint", "BaseItemId": 220, "LimbTarget": true},
              {"Id": 777099, "Kind": "Tourniquet", "BaseItemId": 220},
              null
            ]
            """, HasTemplate, warnings.Add).ToDictionary(item => item.Id);
        Assert(catalogue.Count == 12 && catalogue[221].Capacity == 175 && catalogue[221].LimbTarget,
            "partial overrides keep the other fields and built-in definitions");
        Assert(catalogue[777003].Capacity == 100 && catalogue[777004].BaseItemId == 221,
            "incorrect types and unavailable templates fall back for the affected definition");
        Assert(catalogue[777009].Recipe[0].Id == 777008 && catalogue[777009].Recipe[0].Count == 1f,
            "invalid recipe rows keep the shipped craft recipe");
        Assert(catalogue[777099].Kind == "Splint" && warnings.Count == 5,
            "one valid authored item survives while duplicate and invalid entries are diagnosed");

        warnings.Clear();
        var fallback = MedicalItemCatalog.Load(embedded, "[{", HasTemplate, warnings.Add).ToDictionary(item => item.Id);
        Assert(fallback.Count == 11 && fallback[221].Capacity == 150 && warnings.Count == 1,
            "a malformed override document keeps the full embedded catalogue");
    }

    private static void TestDataAndLocalizationFiles()
    {
        string root = FindRepoRoot();
        string itemsPath = Path.Combine(root, "data", "items.json");
        Assert(File.Exists(itemsPath), "data/items.json missing");

        string[] langs = { "ru", "en", "zh", "ja" };
        var tables = new Dictionary<string, Dictionary<string, string>>();
        foreach (string lang in langs)
        {
            string p = Path.Combine(root, "data", "lang", $"{lang}.json");
            Assert(File.Exists(p), $"data/lang/{lang}.json missing");
            var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(p));
            Assert(dict != null && dict.Count > 0, $"data/lang/{lang}.json empty");
            tables[lang] = dict;
        }

        var baseline = tables["ru"];
        foreach (string lang in langs.Skip(1))
        {
            var cur = tables[lang];
            var missing = baseline.Keys.Except(cur.Keys).ToList();
            var extra = cur.Keys.Except(baseline.Keys).ToList();
            Assert(missing.Count == 0, $"missing in {lang}.json: {string.Join(", ", missing)}");
            Assert(extra.Count == 0, $"extra in {lang}.json: {string.Join(", ", extra)}");
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(itemsPath));
        Assert(doc.RootElement.ValueKind == JsonValueKind.Array, "items.json must be array");
        var ids = new HashSet<int>();
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            int id = el.GetProperty("Id").GetInt32();
            Assert(id == 221 || (id >= 777001 && id <= 777999), $"unexpected item id {id}");
            Assert(ids.Add(id), $"duplicate item id {id}");
            foreach (string lang in langs)
            {
                Assert(tables[lang].TryGetValue($"item.{id}.name", out var name) && !string.IsNullOrWhiteSpace(name),
                    $"missing item.{id}.name in {lang}.json");
                Assert(tables[lang].TryGetValue($"item.{id}.desc", out var desc) && !string.IsNullOrWhiteSpace(desc),
                    $"missing item.{id}.desc in {lang}.json");
            }
        }
        Assert(ids.Contains(221) && ids.Count == 11, $"expected 11 items (221 + 777001..777010), got {ids.Count}");
    }
}
