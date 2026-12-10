using System;
using System.Globalization;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class AdapterTests
    {
        [TestCase("de-DE", "49.99", 49.99)]
        [TestCase("de-DE", "99.99", 99.99)]
        [TestCase("de-DE", "149.99", 149.99)]
        [TestCase("ru-RU", "49.99", 49.99)]
        [TestCase("ru-RU", "99.99", 99.99)]
        [TestCase("ru-RU", "149.99", 149.99)]
        public void ConvertedAmountIsInvariantUnderHostCulture(string culture, string value, decimal expected)
        {
            CultureInfo original = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                decimal actual;
                Assert.IsTrue(TipBotEngine.TryParseConvertedAmount(value, out actual));
                Assert.AreEqual(expected, actual);
            }
            finally
            {
                CultureInfo.CurrentCulture = original;
            }
        }

        [TestCase("49,99")]
        [TestCase("99,99")]
        [TestCase("149,99")]
        [TestCase("1.234,56")]
        [TestCase("1,234.56")]
        [TestCase("1 234,56")]
        public void ConvertedAmountRejectsLocalizedAndGroupedForms(string value)
        {
            decimal actual;
            Assert.IsFalse(TipBotEngine.TryParseConvertedAmount(value, out actual));
        }
    }
}
