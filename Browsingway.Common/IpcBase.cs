using Browsingway.Common.Ipc;
using FlatSharp;
using SharedMemory;
using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace Browsingway.Common;

public class IpcBase : IDisposable
{
	// Upper limit for waiting on the previous message, e.g. if the renderer crashed before confirming it
	private const int ConfirmationTimeoutMs = 1000;

	private readonly RpcBuffer _buffer;

	// The buffer blocks the caller for up to a second per message once the other side stops reading (hang, breakpoint).
	// Messages are therefore sent from a separate thread, the game must never wait for the renderer.
	private readonly BlockingCollection<(byte[] Data, TaskCompletionSource<Task<RpcResponse>> Sent)> _sendQueue = new();

	protected IpcBase(string name)
	{
		_buffer = new RpcBuffer(name, (msgId, data) =>
		{
			HandleCall(RpcCall.Serializer.Parse(data));
		});

		new Thread(SendLoop) { IsBackground = true, Name = $"{name} sender" }.Start();
	}

	private void SendLoop()
	{
		foreach ((byte[] data, TaskCompletionSource<Task<RpcResponse>> sent) in _sendQueue.GetConsumingEnumerable())
		{
			try
			{
				Task<RpcResponse> response = _buffer.RemoteRequestAsync(data);
				sent.SetResult(response);

				// The receiver handles every message in its own task, so they can overtake each other (e.g. keys while typing).
				// Messages are confirmed after they were handled: waiting for that keeps the order.
				Task.WaitAny([response], ConfirmationTimeoutMs);
			}
			catch (Exception e)
			{
				sent.TrySetException(e);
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