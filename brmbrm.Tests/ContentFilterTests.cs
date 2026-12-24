using BrmBrm.Common;

namespace BrmBrm.Tests;

public class ContentFilterTests
{
    [Theory]
    // English
    [InlineData("fuck you")]
    [InlineData("What a FUCKING joke")]
    [InlineData("you're an asshole")]
    [InlineData("go kill yourself")]
    [InlineData("I'll kill you")]
    [InlineData("I will kill you")]
    // Croatian, with and without accents, in different endings
    [InlineData("Jebem ti mater")]
    [InlineData("odjebi")]
    [InlineData("glupa pička")]
    [InlineData("glupa picka")]
    [InlineData("idi u kurac")]
    [InlineData("kurčina")]
    [InlineData("ŠUPČINO")]
    [InlineData("kurvini sinovi")]
    [InlineData("Ubit ću te")]
    [InlineData("ubij se")]
    // Ways around it
    [InlineData("fuuuuck")]
    [InlineData("sh1t")]
    [InlineData("$hit")]
    [InlineData("b1tch")]
    [InlineData("f u c k")]
    [InlineData("f.u.c.k off")]
    [InlineData("fu\u200Bck")]
    [InlineData("ｆｕｃｋ")]
    [InlineData("nice car,bitch!")]
    public void Offensive_text_is_blocked(string text)
    {
        Assert.False(ContentFilter.IsAllowed(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("🏎️🔥👍")]
    // English
    [InlineData("Can you do the pickup at 10:30? I'll be in front of the hotel.")]
    [InlineData("Pick up at Trg bana Jelačića 5, please")]
    [InlineData("Damn, that was fast! Best ride ever.")]
    [InlineData("The acceleration will kill you :)")]
    [InlineData("The cockpit of the RX-7 is great, and so is the Wankel engine")]
    [InlineData("Assetto Corsa made me want a real 911 GT3")]
    [InlineData("The tranny was rebuilt and it has a retarder")]
    [InlineData("As a class A driver I assume it's 180 €/h, 50% less for 30 min?")]
    [InlineData("Say hi to Scunthorpe, and to Mr Dickinson")]
    [InlineData("We stopped for shiitake burgers")]
    // Croatian
    [InlineData("Kvragu, kakav auto! Vožnja je bila odlična.")]
    [InlineData("Kurir dolazi u Kurilovec u pet")]
    [InlineData("Slutim da će biti gužva, imam lošu slutnju")]
    [InlineData("Vidimo se u špici, imam crne špic cipele")]
    [InlineData("Ova vožnja će me ubiti od adrenalina")]
    [InlineData("Najbolji đir u životu, čista petica!")]
    [InlineData("Pokupi me kod pečenjare, pijem piće")]
    [InlineData("Ne pušim i ne pijem u autu")]
    // German for bends in the road
    [InlineData("Die Kurve war super")]
    public void Normal_text_is_allowed(string? text)
    {
        Assert.True(ContentFilter.IsAllowed(text));
    }

    [Fact]
    public void Blocked_text_is_a_400_the_app_can_recognise_without_repeating_the_text()
    {
        var error = Assert.Throws<ApiException>(() => ContentFilter.EnsureAllowed("you bitch"));

        Assert.Equal(400, error.StatusCode);
        Assert.Equal("objectionable_content", error.Code);
        Assert.DoesNotContain("bitch", error.Message);
    }

    [Fact]
    public void Text_that_was_already_saved_can_be_saved_again()
    {
        ContentFilter.EnsureAllowed("Shit hot car", savedText: "Shit hot car");

        Assert.Throws<ApiException>(() => ContentFilter.EnsureAllowed("Shit hot car!", savedText: "Shit hot car"));
    }
}
