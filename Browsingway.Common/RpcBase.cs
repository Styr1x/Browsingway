using Browsingway.Common.Ipc;
using FlatSharp;
using SharedMemory;
using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace Browsingway.Common;

/// <summary>
/// Connection between the plugin and the renderer. Not to be confused with the IPC functions for other plugins, see PluginIpcService.
/// </summary>
public class RpcBase : IDisposable
{
	private volatile RpcBuffer _buffer;

	// The buffer blocks the caller once it is full, e.g. if the other side hangs or is stopped at a breakpoint.
	// Messages are therefore sent from a separate thread, the game must never wait for the renderer.
	private readonly BlockingCollection<(byte[] Data, TaskCompletionSource<Task<RpcResponse>> Sent)> _sendQueue = new();

	protected RpcBase(string name)
	{
		_buffer = CreateBuffer(name);
		new Thread(SendLoop) { IsBackground = true, Name = $"{name} sender" }.Start();
	}

	/// <summary>
	/// Starts over with a new name. Messages the other side hasn't read yet are lost, the event handlers stay.
	/// </summary>
	public void Reconnect(string name)
	{
		RpcBuffer old = _buffer;
		_buffer = CreateBuffer(name);
		old.Dispose(); // also releases the sender if it waits for space
	}

	private RpcBuffer CreateBuffer(string name)
	{
		// Without Ordered every message is handled in its own task, so they can overtake each other (e.g. keys while typing)
		return new RpcBuffer(name, (msgId, data) =>
		{
			HandleCall(RpcCall.Serializer.Parse(data));
		}, new RpcBufferOptions { Dispatch = RpcDispatch.Ordered });
	}

	private void SendLoop()
	{
		foreach ((byte[] data, TaskCompletionSource<Task<RpcResponse>> sent) in _sendQueue.GetConsumingEnumerable())
		{
			try
			{
				sent.SetResult(_buffer.RemoteRequestAsync(data));
			}
			catch (Exception e)
			{
				sent.SetException(e);
			}
		}
	}

	private async Task<RpcResponse> Send(byte[] data)
	{
		TaskCompletionSource<Task<RpcResponse>> sent = new(TaskCreationOptions.RunContinuationsAsynchronously);
		_sendQueue.Add((data, sent));
		return await await sent.Task;
	}

	protected async Task SendCall(IFlatBufferSerializable msg)
	{
		int maxSize = msg.Serializer.GetMaxSize(msg);
		byte[] buffer = new byte[maxSize];
		int bytesWritten = msg.Serializer.Write(buffer, msg);
		await Send(buffer[..bytesWritten]);
	}
	
	protected async Task<T?> SendCall<T>(IFlatBufferSerializable msg) where T : class, IFlatBufferSerializable, new()
	{
		int maxSize = msg.Serializer.GetMaxSize(msg);
		byte[] buffer = new byte[maxSize];
		int bytesWritten = msg.Serializer.Write(buffer, msg);
		var response = await Send(buffer[..bytesWritten]);
		if (!response.Success)
			return null;

		T result = new T();
		return (T)result.Serializer.Parse(response.Data);
	}

	protected virtual void HandleCall(RpcCall call)
	{
	}

	public void Dispose()
	{
		_sendQueue.CompleteAdding();
		_buffer.Dispose();
	}
}