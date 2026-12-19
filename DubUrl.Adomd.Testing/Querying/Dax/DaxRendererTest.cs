using DubUrl.Adomd.Querying.Dax;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DubUrl.Adomd.Testing.Querying.Dax;

public class DaxRendererTest
{
    [TestCase("foo", "'foo'")]
    [TestCase("foo bar", "'foo bar'")]
    [TestCase("'a''b'", "'''a''''b'''")]
    public void Render_Identity_Expected(string value, string expected)
        => Assert.That(new DaxRenderer().Render(value, "Identity"), Is.EqualTo(expected));

    [TestCase(null, "BLANK()")]
    [TestCase("foo", "\"foo\"")]
    [TestCase("foo bar", "\"foo bar\"")]
    [TestCase(1, "1")]
    [TestCase(1.2, "1.2")]
    [TestCase(true, "TRUE")]
    [TestCase("a\"b", "\"a\"\"b\"")]
    [TestCase('"', "\"\"\"\"")]
    public void Render_Value_Expected(object? value, string expected)
        => Assert.That(new DaxRenderer().Render(value, "Value"), Is.EqualTo(expected));

    [Test]
    public void Render_DbNull_Expected()
        => Assert.That(new DaxRenderer().Render(DBNull.Value, "Value"), Is.EqualTo("BLANK()"));

    [TestCase("2023-10-19 16:12:00", "VALUE(\"2023-10-19 16:12:00\")")]
    public void Render_ValueDateTime_Expected(DateTime value, string expected)
        => Assert.That(new DaxRenderer().Render(value, "Value"), Is.EqualTo(expected));
}
