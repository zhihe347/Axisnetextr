using System;
using System.Collections.Generic;

namespace Axisnetextr
{
    [Serializable]
    public sealed class StructuralAnalysisOptions
    {
        public string SolverPath { get; set; } = "";
        public int SeismicGradeOverride { get; set; } = 0; // 0=从模型读取
        public double AlphaMaxOverride { get; set; } = 0; // 0=按抗震等级自动
        public string SeismicDirection { get; set; } = "X";
        public double ConcreteUnitWeightKNPerM3 { get; set; } = 23.54;
        public double GravityLoadFactor { get; set; } = 1.0;
        public double SeismicWeightFactor { get; set; } = 0.85;
        public double SeismicLoadFactor { get; set; } = 1.0;
        public string ConnectionConstitutiveMode { get; set; } = "ELASTIC_DESIGN";
        public int StaticSteps { get; set; } = 10;
        public double ConvergenceTolerance { get; set; } = 1.0e-6;
        public int MaxIterations { get; set; } = 30;
        public int ModeCount { get; set; } = 20;
        public double ShellMeshMaxSizeMm { get; set; } = 500.0;
        public int TimeoutSeconds { get; set; } = 180;
        public double DriftLimitDenominator { get; set; } = 1200.0;
        public double MinShearWeightRatio { get; set; } = 0.032;

        public static StructuralAnalysisOptions CreateDefault(string detectedSolverPath)
        {
            return new StructuralAnalysisOptions { SolverPath = detectedSolverPath ?? "" };
        }

        public IList<string> Validate()
        {
            var errors = new List<string>();
            if (SeismicGradeOverride < 0 || SeismicGradeOverride > 4) errors.Add("抗震等级必须为自动或 1—4 级。");
            if (AlphaMaxOverride < 0 || AlphaMaxOverride > 1) errors.Add("地震影响系数 αmax 必须为 0（自动）或 0—1。");
            if (SeismicDirection != "X" && SeismicDirection != "Y") errors.Add("地震作用方向必须为 X 或 Y。");
            if (ConnectionConstitutiveMode != "ELASTIC_DESIGN" && ConnectionConstitutiveMode != "NONLINEAR_RESEARCH")
                errors.Add("连接本构模式必须为线弹性设计分析或非线性研究分析。");
            CheckRange(errors, ConcreteUnitWeightKNPerM3, 1, 50, "混凝土重度");
            CheckRange(errors, GravityLoadFactor, 0, 5, "重力荷载系数");
            CheckRange(errors, SeismicWeightFactor, 0, 2, "重力荷载代表值系数");
            CheckRange(errors, SeismicLoadFactor, 0, 5, "地震作用放大系数");
            if (StaticSteps < 1 || StaticSteps > 1000) errors.Add("静力分析步数必须为 1—1000。");
            CheckRange(errors, ConvergenceTolerance, 1e-12, 1e-1, "收敛容差");
            if (MaxIterations < 1 || MaxIterations > 10000) errors.Add("每步最大迭代次数必须为 1—10000。");
            if (ModeCount < 1 || ModeCount > 60) errors.Add("模态阶数必须为 1—60。");
            CheckRange(errors, ShellMeshMaxSizeMm, 100, 2000, "四边形壳网格最大边长");
            if (TimeoutSeconds < 5 || TimeoutSeconds > 3600) errors.Add("求解超时必须为 5—3600 秒。");
            CheckRange(errors, DriftLimitDenominator, 100, 10000, "层间位移角限值分母");
            CheckRange(errors, MinShearWeightRatio, 0, 1, "最小剪重比");
            return errors;
        }

        public double ResolveAlphaMax(int effectiveGrade)
        {
            if (AlphaMaxOverride > 0) return AlphaMaxOverride;
            if (effectiveGrade == 1) return 0.32;
            if (effectiveGrade == 2) return 0.16;
            return 0.08;
        }

        /// <summary>
        /// 用户输入值是最短等待时间。大型壳模型和高阶模态分析会自动获得更长的
        /// 有限等待时间，避免正常计算被固定的 60 秒总时限误杀。
        /// </summary>
        public int ResolveEffectiveTimeoutSeconds(int nodeCount, int elementCount)
        {
            int safeNodes = Math.Max(0, nodeCount);
            int safeElements = Math.Max(0, elementCount);
            int nodeBands = (safeNodes + 999) / 1000;
            int elementBands = (safeElements + 999) / 1000;
            long estimated = 60L + nodeBands * 15L + elementBands * 8L + Math.Max(1, ModeCount) * 8L;
            long effective = Math.Max(TimeoutSeconds, estimated);
            return (int)Math.Min(1800L, Math.Max(5L, effective));
        }

        private static void CheckRange(ICollection<string> errors, double value, double min, double max, string name)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value < min || value > max)
                errors.Add(name + "必须在 " + min + "—" + max + " 范围内。");
        }
    }
}
