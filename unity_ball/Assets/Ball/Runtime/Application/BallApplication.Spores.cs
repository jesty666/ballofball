using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Events;

namespace Ball.Runtime
{
    [Serializable] public sealed class SporeItemDto
    {public int id,target,progress,price,rarity,achievementTarget,achievementProgress;public string name,resource,metric,task,acquisition,category,achievementTask;public bool owned,canRedeem;}
    [Serializable] public sealed class SporeCollectionDto
    {public int equippedId,ownedCount,total,filteredTotal,offset,limit,shopCount,achievementCount;public WalletDto wallet;public string progressNote,progressScope,filter,query,category,sort;public SporeItemDto[] items;}
    [Serializable] public sealed class SporeViewDto
    {public int offset,limit=12;public string filter="shop",query="",category="all",sort="default";}
    [Serializable] public sealed class SporeSlotDto {public int slot,id;}
    public sealed partial class BallApplication
    {
        private string sporeAccount;
        private SporeViewDto sporeView;private int sporeLoadVersion;
        private void OpenSporeHouse()
        {
            if(business==null||!business.LoggedIn){ShowNetworkAuth(false);ui.NetworkMessage("登录后进入魔法屋");return;}
            int generation=NewNetworkPage();ReleaseMatch();Route=AppRoute.Home;
            sporeView=new SporeViewDto();
            ui.SporeHouse(null,id=>EquipSpore(id,generation),ShowHome,()=>LoadSporeHouse(generation),id=>PurchaseSpore(id,generation),
                view=>{sporeView=view;LoadSporeHouse(generation);},id=>RedeemSpore(id,generation),OpenSporeResources);
            LoadSporeHouse(generation);
        }
        private async void LoadSporeHouse(int generation)
        {
            var client=business;int load=++sporeLoadVersion;ui.SporeHouseLoading(true);
            try {
                var data=await client.Spores(sporeView,networkLifetime.Token);
                if(!NetworkCurrent(generation)||client!=business||load!=sporeLoadVersion)return;
                SporeAppearance.SetEquipped(data.equippedId);ApplyWallet(data.wallet);ui.UpdateSporeHouse(data);
            } catch(Exception){if(NetworkCurrent(generation)&&load==sporeLoadVersion)ui.SporeHouseError("暂时无法读取孢子，请刷新重试");}
            finally{if(NetworkCurrent(generation)&&load==sporeLoadVersion)ui.SporeHouseLoading(false);}
        }
        private async void EquipSpore(int id,int generation)
        {
            if(networkOperation||!NetworkCurrent(generation))return;networkOperation=true;ui.SporeHouseBusy(true);
            var client=business;
            try {
                var data=await client.EquipSpore(id,networkLifetime.Token);
                if(!NetworkCurrent(generation)||client!=business)return;
                SporeAppearance.SetEquipped(data.equippedId);ApplyWallet(data.wallet);LoadSporeHouse(generation);
            } catch(Exception error) {if(NetworkCurrent(generation))ui.SporeHouseError(error.Message=="spore_locked"?"孢子尚未解锁":"保存失败，请重试");}
            finally{if(NetworkCurrent(generation)){networkOperation=false;ui.SporeHouseBusy(false);}}
        }
        private async void PurchaseSpore(int id,int generation)
        {
            if(networkOperation||!NetworkCurrent(generation))return;networkOperation=true;ui.SporeHouseBusy(true);var client=business;
            try {var data=await client.PurchaseSpore(id,networkLifetime.Token);
                if(!NetworkCurrent(generation)||client!=business)return;
                ApplyWallet(data.wallet);LoadSporeHouse(generation);ui.SporeHouseError("兑换成功！可立即使用，也可在已拥有中查看。");}
            catch(Exception error){if(NetworkCurrent(generation))ui.SporeHouseError(error.Message=="insufficient_star_beans"?"星豆不足，完成匹配对局可获得星豆":"兑换未确认，请刷新后重试；重复兑换不会再次扣款。");}
            finally{if(NetworkCurrent(generation)){networkOperation=false;ui.SporeHouseBusy(false);}}
        }
        private async void RedeemSpore(int id,int generation)
        {
            if(networkOperation||!NetworkCurrent(generation))return;networkOperation=true;ui.SporeHouseBusy(true);var client=business;
            try{var data=await client.RedeemSpore(id,networkLifetime.Token);if(!NetworkCurrent(generation)||client!=business)return;
                ApplyWallet(data.wallet);LoadSporeHouse(generation);}
            catch(Exception error){if(NetworkCurrent(generation))ui.SporeHouseError(error.Message=="spore_achievement_incomplete"?"成就尚未达成，完成更多匹配对局后再来兑换":"兑换未确认，请刷新后重试");}
            finally{if(NetworkCurrent(generation)){networkOperation=false;ui.SporeHouseBusy(false);}}
        }
        private async void RefreshEquippedSpore()
        {
            var client=business;string account=client!=null&&client.LoggedIn?client.Session.account.id:null;
            if(sporeAccount!=account){sporeAccount=account;SporeAppearance.SetEquipped(0);SporeAppearance.ResetRoom();}
            if(account==null)return;
            try {var data=await client.Spores(networkLifetime.Token);
                if(client==business&&client.LoggedIn&&client.Session.account.id==account)SporeAppearance.SetEquipped(data.equippedId);}
            catch(Exception){/* Keep this account's last confirmed loadout during transient HTTP failures. */}
        }
    }
}
