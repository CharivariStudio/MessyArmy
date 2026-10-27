namespace Messy.Core.Interfaces;

public interface IData<out T>
{
    T Data { get; }
}