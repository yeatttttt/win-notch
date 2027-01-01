using static WinNotch.Integration.FileDropRouting;

int checks=0;
void Check(bool ok,string detail)
{
    if(!ok) throw new InvalidOperationException(detail);
    checks++;
}
foreach(var format in new[]{false,true})
foreach(var copy in new[]{false,true})
foreach(var blocked in new[]{false,true})
foreach(var busy in new[]{false,true})
foreach(var phone in Enum.GetValues<PhoneAvailability>())
foreach(var zone in Enum.GetValues<Zone>())
{
    var s=new State(format,copy,blocked,busy,phone);
    var d=Evaluate(s,zone);
    bool allowed=format&&copy&&!blocked&&zone!=Zone.None&&
        !(busy&&zone is Zone.Shelf or Zone.ShelfAndPhone)&&
        !(zone==Zone.Phone&&phone==PhoneAvailability.Unavailable);
    Check(d.Accepted==allowed,"acceptance matrix");
    Check(d.SaveShelf==(allowed&&zone is Zone.Shelf or Zone.ShelfAndPhone),"shelf route matrix");
    Check(d.RequiresPhoneConsent==(allowed&&zone!=Zone.Shelf&&phone!=PhoneAvailability.Unavailable),"phone consent matrix");
    Check(Commit(s,zone,0)==default,"empty payload rejects");
    Check(Commit(s,zone,3)==d,"drop recomputes same decision");
    if(allowed&&zone==Zone.ShelfAndPhone&&phone==PhoneAvailability.Unavailable)
        Check(d.Feedback==Feedback.ShelfPhoneUnavailable,"explicit fallback feedback");
}
var preview=new State(true,true,false,false,PhoneAvailability.SelectedRecipient);
Check(Evaluate(preview,Zone.Phone).RequiresPhoneConsent,"phone is only pending");
Check(!Commit(preview with{Phone=PhoneAvailability.Unavailable},Zone.Phone,1).Accepted,"lost phone rejects right");
Check(Commit(preview with{Phone=PhoneAvailability.Unavailable},Zone.ShelfAndPhone,1)==new Decision(Route.ShelfOnly,Feedback.ShelfPhoneUnavailable),"lost phone preserves shelf");
Check(Commit(preview,Zone.Shelf,1)==new Decision(Route.ShelfOnly,Feedback.CopyToShelf),"final hit supersedes previous hover");
Check(!Commit(preview,(Zone)99,1).Accepted,"invalid zone rejects");
Check(Commit(preview with{Phone=(PhoneAvailability)99},Zone.ShelfAndPhone,1).Feedback==Feedback.ShelfPhoneUnavailable,"invalid phone fails closed");
Check(!Commit(preview,Zone.Shelf,-1).Accepted,"negative count rejects");
Console.WriteLine($"PASS {checks} pure drop routing checks; no file or network operations");
