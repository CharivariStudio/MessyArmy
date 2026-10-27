namespace Messy.Core.Interfaces;

public interface IIdentifiable<out T> where T : unmanaged
{
    T Id { get; }
}