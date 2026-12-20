namespace Ate.Collaboration;

internal static class WorkflowSchema
{
    internal static object Drafts(string name)
    {
        static object Item(object properties,params string[] required) =>
            new { type="object",properties,required,additionalProperties=false };
        static object List(object items,int max,int min=1) =>
            new { type="array",items,minItems=min,maxItems=max };
        var text=new { type="string" };
        var key=new { type="string",pattern="^[A-Za-z0-9_]{1,20}$" };
        var number=new { type="number" };
        var fields=new { type="object",additionalProperties=text };
        if (name=="ate_source_register")
            return List(Item(new
            {
                id=key,title=new {type="string",minLength=1,maxLength=128},edition=new {type="string",maxLength=64},
                sha256=new {type="string",pattern="^[0-9a-fA-F]{64}$"}
            },"id","title"),16);
        var source=Item(new {source=key,page=new {type="integer",minimum=1},clause=new {type="string",minLength=1,maxLength=64},
            quote=new {type="string",minLength=1,maxLength=1024}},"source","clause","quote");
        var range=Item(new { low=number,high=number,unit=text,basis=new {type="string",@enum=new[]{"source","suggestion"}} },"low","high","unit");
        var step=Item(new
        {
            id=key, action=key, title=text, parent=text, input=text, inputB=text, value=number,
            unit=text, points=List(number,128), rule=text,low=number,high=number,note=text
        },"id","action","title");
        if (name=="ate_flow_from_recipe")
            return List(Item(new {id=key,requirement=key,recipe=new { type="integer",minimum=1 },group=text,fields,title=text},
                "id","requirement","recipe"),16);
        return List(name=="ate_requirement_propose"
            ? Item(new {id=key,title=text,sources=List(source,8),method=text,conditions=text,criterion=text,range,missing=text,fields,
                recordOnly=new {type="boolean"}},"id","title","sources","method","conditions","criterion")
            : Item(new {id=key,title=text,requirements=List(key,16),steps=List(step,64,0),group=text,missing=text,fields},
                "id","title","requirements","steps"),16);
    }
}
