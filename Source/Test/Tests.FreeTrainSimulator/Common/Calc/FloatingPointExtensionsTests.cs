using FreeTrainSimulator.Common.Calc;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Common.Calc
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public class FloatingPointExtensionsTests
    {
        [TestMethod]
        [DataRow(double.Epsilon, true, true)]
        [DataRow(0.0, false, true)]
        [DataRow(-0.0, false, true)]
        [DataRow(-double.Epsilon, false, false)]
        [DataRow(double.PositiveInfinity, false, false)]
        [DataRow(double.NegativeInfinity, false, false)]
        [DataRow(double.NaN, false, false)]
        public void ChecksFinitenessAndSign(double value, bool positive, bool nonNegative)
        {
            Assert.AreEqual(positive, value.IsFinitePositive());
            Assert.AreEqual(nonNegative, value.IsFiniteNonNegative());
        }
    }
}