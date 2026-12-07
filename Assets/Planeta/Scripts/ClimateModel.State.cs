using System;
using System.IO;

namespace Planeta
{
    /// <summary>
    /// Estado completo do clima para as partidas salvas (SaveData): tudo o que o passo seguinte lê do passo
    /// anterior. Os campos derivados (albedo, neve, superfície, insolação) são refeitos depois de ler.
    /// Ao criar uma variável nova que guarda memória entre passos, acrescente-a aqui (no fim, com a versão).
    /// </summary>
    public partial class ClimateModel
    {
        const int StateVersion = 1;

        public void WriteFullState(BinaryWriter w)
        {
            w.Write(StateVersion);
            w.Write(Count); w.Write(Day); w.Write(CompletedYears); w.Write(HasAnnualMean); w.Write(_annualSeconds); w.Write(_accYear);
            StateIO.Floats(w, T); StateIO.Floats(w, AnnualMean); StateIO.Floats(w, _annualAcc); StateIO.Floats(w, IceThick);
            // camada de mistura sazonal (null até o primeiro passo com ela)
            StateIO.Floats(w, _mls); StateIO.Floats(w, _tb);
            // gelo dos continentes, por faixa de altitude
            w.Write(_nbH);
            StateIO.Floats(w, _bandH); StateIO.Doubles(w, _dayT); StateIO.Doubles(w, _dayP);
            StateIO.Doubles(w, _smbYearAcc); StateIO.Floats(w, _smbBandYear); StateIO.Floats(w, IceSmbYear);
            for (int k = 0; k < 12; k++) StateIO.Floats(w, _smbRing[k]);
            w.Write(_ringNext); w.Write(_ringFilled);
            for (int k = 0; k < 12; k++) w.Write(_ringSec[k]);
            w.Write(_iceSeconds); w.Write(_blockSeconds);
        }

        /// <summary>
        /// Lê o estado gravado por WriteFullState sobre a superfície já carregada (LoadSurface). false se não serve
        /// (outra malha ou outra versão); aí o clima fica como estava.
        /// </summary>
        public bool ReadFullState(BinaryReader r)
        {
            try
            {
                if (r.ReadInt32() != StateVersion || r.ReadInt32() != Count) return false;
                Day = r.ReadDouble(); CompletedYears = r.ReadInt32(); HasAnnualMean = r.ReadBoolean();
                _annualSeconds = r.ReadDouble(); _accYear = r.ReadInt32();
                StateIO.Floats(r, T); StateIO.Floats(r, AnnualMean); StateIO.Floats(r, _annualAcc); StateIO.Floats(r, IceThick);
                var mls = StateIO.FloatsNew(r); var tb = StateIO.FloatsNew(r);
                if (mls != null && tb != null && mls.Length == Count && tb.Length == Count) { _mls = mls; _tb = tb; } else { _mls = null; _tb = null; }
                int nb = r.ReadInt32();
                bool iceOk = nb == _nbH;
                iceOk &= StateIO.Floats(r, iceOk ? _bandH : null);
                iceOk &= StateIO.Doubles(r, iceOk ? _dayT : null) & StateIO.Doubles(r, iceOk ? _dayP : null);
                iceOk &= StateIO.Doubles(r, iceOk ? _smbYearAcc : null) & StateIO.Floats(r, iceOk ? _smbBandYear : null) & StateIO.Floats(r, iceOk ? IceSmbYear : null);
                for (int k = 0; k < 12; k++) iceOk &= StateIO.Floats(r, iceOk ? _smbRing[k] : null);
                int rn = r.ReadInt32(), rf = r.ReadInt32();
                var rs = new double[12]; for (int k = 0; k < 12; k++) rs[k] = r.ReadDouble();
                double isec = r.ReadDouble(), bsec = r.ReadDouble();
                if (iceOk) { _ringNext = rn; _ringFilled = rf; Array.Copy(rs, _ringSec, 12); _iceSeconds = isec; _blockSeconds = bsec; }
                else ResetIce();   // gelo do início (o resto do clima vale)
                SumBands();
                ApplyIceToSurface();
                _insDay = double.NaN;
                ComputeInsolation(DayOfYear);
                UpdateDiagnostics();
                return true;
            }
            catch (Exception) { return false; }
        }
    }
}
