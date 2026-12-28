using System.Text;
using DeliveryPlanning;
using Xunit;

namespace Lab11.Tests;

public class OrderTests
{
    [Fact(DisplayName="UC9. Порядок стовпців, номер із нулем і кома в адресі CSV")]
    public void MapColumns()
    {
        using var file=new MemoryStream(Encoding.UTF8.GetBytes(
            "Телефон,Одержувач,Адреса,До,Від,Маса,Об’єм,Хвилини\n0501122334,Олена,\"Київ, Хрещатик\",16:00,10:00,4,1,15"));
        var table=OrderImporter.ReadTable(file,".csv");
        Assert.Equal(new[]{1,0,2,5,6,4,3,7},table.Mapping);
        var row=Assert.Single(table.Rows);
        Assert.Equal("0501122334",row[0]);
        Assert.Equal("Київ, Хрещатик",row[2]);
    }

    [Theory(DisplayName="UC9, UC10. Перевірка меж часу, маси й тривалості")]
    [InlineData("09:00","12:00","1,25","0",true)]
    [InlineData("12:00","09:00","1","5",false)]
    [InlineData("25:00","12:00","1","5",false)]
    [InlineData("09:00","12:00","-1","5",false)]
    [InlineData("09:00","12:00","1","2.5",false)]
    public void Validate(string start,string end,string kg,string minutes,bool ok)
    {
        var input=new DeliveryInput("Олег","0501234567","Київ",kg,"0.08",start,end,minutes);
        var error=OrderImporter.Validate(input,out var parsed);
        Assert.Equal(ok,error==null);
        if (ok) Assert.Equal(1.25,parsed.Weight);
    }
}
