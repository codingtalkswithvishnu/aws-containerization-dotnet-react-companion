using Shop.Core;
namespace Shop.Hosting;

public sealed class BoundedDrafts(IDescriptionDrafts inner,int concurrency) : IDescriptionDrafts,IDisposable
{
    private readonly SemaphoreSlim slots=new(concurrency,concurrency);
    public async Task<string> Draft(Product product,CancellationToken ct)
    {
        if(!await slots.WaitAsync(0,ct))throw new BusinessFault("drafts_busy",503);
        try{return await inner.Draft(product,ct);}
        finally{slots.Release();}
    }
    public void Dispose()=>slots.Dispose();
}
