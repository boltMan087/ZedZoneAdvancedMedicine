using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime;
using AdvancedMedicine.Trauma;
using AdvancedMedicine.Trauma.Conditions;
using UnityEngine;

namespace AdvancedMedicine.DebugTools;

/// <summary>Observe real Update ticks rather than calling TraumaSystem.Tick directly.</summary>
internal sealed class RuntimeTraumaScenario : IDisposable
{
    private readonly HumanCharacterController _player = LocalPlayer.Alive();
    private readonly List<object> _results = new();
    private readonly string _originalTrauma;
    private readonly (float Hp, float Bleed)[] _parts = new (float, float)[TraumaState.Count];
    private readonly float _hp, _blood, _scale;
    private readonly TraumaPreset _preset;
    private int _stage;
    private float _readyAt, _beforeHp, _beforeBlood;
    private int _painkillerSettlements;
    private CharacterActionManager _painkillerActions;

    internal bool ActionRunning => true;

    internal RuntimeTraumaScenario()
    {
        if (_player == null) throw new InvalidOperationException("No runtime test player.");
        _originalTrauma = TraumaState.For(_player).Serialize();
        _hp = _player.hp;
        _blood = _player.characterData.characterStatusData.bloodVolume;
        _scale = Time.timeScale;
        _preset = TraumaConfig.Preset.Value;
        for (int i = 0; i < _parts.Length; i++)
        {
            var part = _player.characterData.bodypartsData.GetBodyPartDataByID(i);
            _parts[i] = (part.hp, part.bleedingStopTime);
        }
    }

    internal object Tick()
    {
        if (_stage >= 3) return CheckVanillaPainkiller();
        if (_readyAt == 0f) { Prepare(); return null; }
        if (Time.realtimeSinceStartup < _readyAt) return null;
        var state = TraumaState.For(_player);
        float blood = _player.characterData.characterStatusData.bloodVolume;
        float fracture = state.Parts[TraumaState.RLeg].FractureHealLeft;
        if (blood >= _beforeBlood || _player.hp >= _beforeHp || fracture >= 19.9f || state.PainkillerLeft >= 9.9f)
            throw new InvalidOperationException($"Medical Update stalled in {Balance.Preset}: blood={blood}, hp={_player.hp}, fracture={fracture}, painkiller={state.PainkillerLeft}.");
        if (Balance.Preset == TraumaPreset.Standard && !state.Critical)
            throw new InvalidOperationException("Critical vital injury was not retained during the runtime tick.");
        _results.Add(new { preset = Balance.Preset.ToString(), beforeHp = _beforeHp, afterHp = _player.hp,
            beforeBlood = _beforeBlood, afterBlood = blood, fracture, painkiller = state.PainkillerLeft });
        if (++_stage < 3) Prepare();
        else StartPainkiller(cancel: true);
        return null;
    }

    private void StartPainkiller(bool cancel)
    {
        var state = TraumaState.For(_player);
        state.PainkillerLeft = 0f;
        state.PainkillerWasOn = false;
        _painkillerActions = CharacterActionManager.instance;
        var manager = ItemManager.instance;
        var painkiller = manager.GetRandomDataByAttr(manager.GetItemAttrById(222), false);
        _player.UseFood(painkiller, DelegateSupport.ConvertDelegate<Il2CppSystem.Func<bool>>(new Func<bool>(() =>
        {
            _painkillerSettlements++;
            return true;
        })));
        if (!_painkillerActions.HasUseFoodAction(_player) || state.Painkilled)
            throw new InvalidOperationException("Vanilla painkiller must queue treatment without applying its effect.");
        if (cancel) _painkillerActions.CancelCharacterActions(_player);
        _readyAt = Time.realtimeSinceStartup + 12f;
    }

    private object CheckVanillaPainkiller()
    {
        if (_painkillerActions.HasUseFoodAction(_player))
        {
            if (Time.realtimeSinceStartup >= _readyAt)
                throw new InvalidOperationException("Vanilla painkiller action did not settle in time.");
            return null;
        }

        bool painkilled = TraumaState.For(_player).Painkilled;
        if (_stage == 3)
        {
            if (_painkillerSettlements != 0 || painkilled)
                throw new InvalidOperationException("Cancelling vanilla painkiller treatment consumed it or applied its effect.");
            _stage++;
            StartPainkiller(cancel: false);
            return null;
        }
        if (_painkillerSettlements != 1 || !painkilled)
            throw new InvalidOperationException("Successful vanilla painkiller treatment did not settle its effect exactly once.");
        return new { passed = true, updates = _results, vanillaPainkillerSettlements = _painkillerSettlements };
    }

    private void Prepare()
    {
        var state = TraumaState.For(_player);
        state.Reset();
        TraumaConfig.Preset.Value = (TraumaPreset)_stage;
        for (int i = 0; i < _parts.Length; i++)
        {
            var part = _player.characterData.bodypartsData.GetBodyPartDataByID(i);
            part.hp = part.maxHP;
            part.bleedingStopTime = 0f;
        }
        _player.hp = _beforeHp = TraumaSystem.MaxHp(_player);
        _player.characterData.characterStatusData.bloodVolume = _beforeBlood = BloodState.MaxBlood;
        HeavyBleedCondition.SetActive(state, TraumaState.RArm,
            _player.characterData.bodypartsData.GetBodyPartDataByID(TraumaState.RArm), true);
        state.SetFracture(TraumaState.RLeg, true, 20f);
        state.SetPainkiller(10f);
        if (Balance.Preset == TraumaPreset.Standard)
        {
            _player.characterData.bodypartsData.GetBodyPartDataByID(TraumaState.Head).hp = 0f;
            state.SetCritical(TraumaState.Head, true);
        }
        GameController.instance.SetTimeScale(1f);
        _readyAt = Time.realtimeSinceStartup + 1.4f;
    }

    public void Dispose()
    {
        _painkillerActions?.CancelCharacterActions(_player);
        TraumaConfig.Preset.Value = _preset;
        TraumaState.For(_player).Deserialize(_originalTrauma);
        for (int i = 0; i < _parts.Length; i++)
        {
            var part = _player.characterData.bodypartsData.GetBodyPartDataByID(i);
            part.hp = _parts[i].Hp;
            part.bleedingStopTime = _parts[i].Bleed;
        }
        _player.hp = _hp;
        _player.characterData.characterStatusData.bloodVolume = _blood;
        GameController.instance.SetTimeScale(_scale);
    }
}
