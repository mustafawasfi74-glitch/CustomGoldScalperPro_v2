using System;
using System.Linq;
using cAlgo.API;
using cAlgo.API.Indicators;

namespace cAlgo.Robots
{
    [Robot(TimeZone = TimeZones.ArabicStandardTime, AccessRights = AccessRights.None)]
    public class CustomGoldScalperPro_v2 : Robot
    {
        [Parameter("Base Lots", DefaultValue = 0.01, MinValue = 0.01)]
        public double BaseLots { get; set; }

        [Parameter("Reverse Lots", DefaultValue = 0.02, MinValue = 0.01)]
        public double ReverseLots { get; set; }

        [Parameter("Main TP ($)", DefaultValue = 2.00)]
        public double MainTP { get; set; }

        [Parameter("Main SL ($)", DefaultValue = 4.00)]
        public double MainSL { get; set; }

        [Parameter("BreakEven ($)", DefaultValue = 1.00)]
        public double BreakEvenTrigger { get; set; }

        [Parameter("Reverse Trigger ($)", DefaultValue = 2.00)]
        public double ReverseTrigger { get; set; }

        [Parameter("Reverse TP ($)", DefaultValue = 3.50)]
        public double ReverseTP { get; set; }

        [Parameter("Reverse SL ($)", DefaultValue = 3.00)]
        public double ReverseSL { get; set; }

        [Parameter("Basket TP ($)", DefaultValue = 1.50)]
        public double BasketTP { get; set; }

        [Parameter("Daily Target ($)", DefaultValue = 50.00)]
        public double DailyTarget { get; set; }

        [Parameter("Loss Limit", DefaultValue = 6)]
        public int LossLimit { get; set; }

        [Parameter("Cooldown (Min)", DefaultValue = 30)]
        public int CooldownMins { get; set; }

        [Parameter("Max Spread (Pips)", DefaultValue = 3.5)]
        public double MaxSpread { get; set; }

        [Parameter("Start Hour", DefaultValue = 3)]
        public int StartHour { get; set; }

        [Parameter("End Hour", DefaultValue = 17)]
        public int EndHour { get; set; }

        private ExponentialMovingAverage _ema1, _ema5;
        private RelativeStrengthIndex _rsi1;
        private DirectionalMovementSystem _adx1;
        private const string L1 = "V2_Main", L2 = "V2_Rev";
        private DateTime _lastTime = DateTime.MinValue, _coolEnd = DateTime.MinValue;
        private int _day = -1, _tot = 0, _win = 0, _loss = 0, _seqLoss = 0;
        private double _startBal = 0;
        private bool _doneToday = false, _revOpen = false, _be1 = false, _be2 = false;

        protected override void OnStart()
        {
            var m5 = MarketData.GetBars(TimeFrame.Minute5);
            _ema1 = Indicators.ExponentialMovingAverage(Bars.ClosePrices, 9);
            _ema5 = Indicators.ExponentialMovingAverage(m5.ClosePrices, 20);
            _rsi1 = Indicators.RelativeStrengthIndex(Bars.ClosePrices, 14);
            _adx1 = Indicators.DirectionalMovementSystem(14);
            _day = Time.Day;
            _startBal = Account.Balance;
            Positions.Closed += OnPosClosed;
        }

        private void OnPosClosed(PositionClosedEventArgs e)
        {
            var p = e.Position;
            if (p.SymbolName != SymbolName || (p.Label != L1 && p.Label != L2)) return;
            _tot++;
            if (p.NetProfit > 0.05) { _win++; _seqLoss = 0; }
            else if (p.NetProfit < -0.05)
            {
                _loss++; _seqLoss++;
                if (_seqLoss >= LossLimit) { _coolEnd = Time.AddMinutes(CooldownMins); _seqLoss = 0; }
            }
            double rate = _tot > 0 ? (_win * 100.0 / _tot) : 0;
            Print("V2 Stats -> Total: {0} | Win: {1} | Loss: {2} | Rate: {3:F1}%", _tot, _win, _loss, rate);
        }

        protected override void OnTick()
        {
            if (Time.Day != _day) { _day = Time.Day; _startBal = Account.Balance; _doneToday = false; _seqLoss = 0; }
            ManagePositions();
            if (Account.Balance - _startBal >= DailyTarget)
            {
                if (!_doneToday) { _doneToday = true; foreach (var p in Positions.FindAll("", SymbolName).Where(x => x.Label == L1 || x.Label == L2)) ClosePosition(p); }
                return;
            }
            if (Time.Hour < StartHour || Time.Hour >= EndHour || Time < _coolEnd) return;
            if ((Symbol.Spread / Symbol.PipSize) > MaxSpread || (Time - _lastTime).TotalSeconds < 2) return;

            var active = Positions.FindAll("", SymbolName).Where(p => p.Label == L1 || p.Label == L2).ToArray();
            if (active.Length == 0)
            {
                _revOpen = false; _be1 = false; _be2 = false;
                OpenMain();
            }
        }

        private void ManagePositions()
        {
            var p1 = Positions.Find(L1, SymbolName);
            var p2 = Positions.Find(L2, SymbolName);

            if (p1 != null && p2 != null && (p1.NetProfit + p2.NetProfit >= BasketTP))
            {
                ClosePosition(p1); ClosePosition(p2); return;
            }

            if (p1 != null)
            {
                if (p1.NetProfit >= MainTP || p1.NetProfit <= -MainSL) { ClosePosition(p1); return; }
                if (!_be1 && p1.NetProfit >= BreakEvenTrigger)
                {
                    double be = p1.TradeType == TradeType.Buy ? p1.EntryPrice + 2 * Symbol.PipSize : p1.EntryPrice - 2 * Symbol.PipSize;
                    ModifyPosition(p1, be, p1.TakeProfit); _be1 = true;
                }
                if (!_revOpen && p2 == null && p1.NetProfit <= -ReverseTrigger)
                {
                    double pr = Symbol.Bid, e1 = _ema1.Result.LastValue, r = _rsi1.Result.LastValue;
                    bool revBuy = (p1.TradeType == TradeType.Sell) && (pr > e1) && (r > 53);
                    bool revSell = (p1.TradeType == TradeType.Buy) && (pr < e1) && (r < 47);
                    if (revBuy || revSell)
                    {
                        var res = ExecuteMarketOrder(revBuy ? TradeType.Buy : TradeType.Sell, SymbolName, Symbol.QuantityToVolumeInUnits(ReverseLots), L2);
                        if (res.IsSuccessful) { _revOpen = true; _lastTime = Time; }
                    }
                }
            }

            if (p2 != null)
            {
                if (p2.NetProfit >= ReverseTP || p2.NetProfit <= -ReverseSL) { ClosePosition(p2); return; }
                if (!_be2 && p2.NetProfit >= 1.50)
                {
                    double be = p2.TradeType == TradeType.Buy ? p2.EntryPrice + 2 * Symbol.PipSize : p2.EntryPrice - 2 * Symbol.PipSize;
                    ModifyPosition(p2, be, p2.TakeProfit); _be2 = true;
                }
            }
        }

        private void OpenMain()
        {
            if (_adx1.ADX.LastValue < 16) return;
            double pr = Symbol.Bid, e1 = _ema1.Result.LastValue, e5 = _ema5.Result.LastValue, r = _rsi1.Result.LastValue;
            double vol = Symbol.QuantityToVolumeInUnits(BaseLots);
            if (pr > e1 && pr > e5 && r > 51 && r < 68)
            {
                if (ExecuteMarketOrder(TradeType.Buy, SymbolName, vol, L1).IsSuccessful) _lastTime = Time;
            }
            else if (pr < e1 && pr < e5 && r < 49 && r > 32)
            {
                if (ExecuteMarketOrder(TradeType.Sell, SymbolName, vol, L1).IsSuccessful) _lastTime = Time;
            }
        }
    }
}
