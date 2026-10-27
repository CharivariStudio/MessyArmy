using Messy.Core.Interfaces;
using Messy.Core.Model;

namespace Messy.Core.Data;

public interface IMessyData<out T> : IData<T>, IMessyId 
{
    
}