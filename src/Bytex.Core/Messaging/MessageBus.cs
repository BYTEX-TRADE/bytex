using System.Text.RegularExpressions;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bytex.Core.Messaging;

public abstract record Request(Guid Id, string CallbackEndpoint, UnixNanos CreatedTime);

public abstract record Response(Guid CorrelationId, UnixNanos CreatedTime);

public interface IMessageBus
{
    ModuleHostId ModuleHostId { get; }

    void Subscribe(string topicPattern, Action<object> handler, int priority = 0);

    void Unsubscribe(string topicPattern, Action<object> handler);

    void Publish(string topic, object message);

    void Register(string endpoint, Action<object> handler);

    void Deregister(string endpoint);

    bool IsRegistered(string endpoint);

    void Send(string endpoint, object message);

    void Request(string endpoint, Request request, Action<Response> callback);

    void Respond(Response response);

    bool HasSubscribers(string topic);

    IReadOnlyList<string> Topics { get; }

    IReadOnlyList<string> Endpoints { get; }

    long SentCount { get; }

    long PublishedCount { get; }
}

/// <summary>
/// Single-threaded message bus with pattern subscriptions, point-to-point endpoints, and correlated request/response.
/// </summary>
public sealed class MessageBus : IMessageBus
{
    private readonly Dictionary<string, List<Subscription>> _subscriptions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Subscription[]> _resolved = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Action<object>> _endpoints = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, Action<Response>> _pending = new();
    private readonly ILogger _log;
    private readonly Action<Exception, object, object>? _onHandlerError;

    public MessageBus(ModuleHostId moduleHostId, ILoggerFactory? loggerFactory = null, Action<Exception, object, object>? onHandlerError = null)
    {
        ModuleHostId = moduleHostId;
        _log = loggerFactory?.CreateLogger<MessageBus>() ?? NullLogger<MessageBus>.Instance;
        _onHandlerError = onHandlerError;
    }

    public ModuleHostId ModuleHostId { get; }

    public long SentCount { get; private set; }

    public long PublishedCount { get; private set; }

    public IReadOnlyList<string> Topics => _subscriptions.Keys.ToList();

    public IReadOnlyList<string> Endpoints => _endpoints.Keys.ToList();

    public void Subscribe(string topicPattern, Action<object> handler, int priority = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(topicPattern);
        ArgumentNullException.ThrowIfNull(handler);

        if (!_subscriptions.TryGetValue(topicPattern, out List<Subscription>? list))
        {
            list = new List<Subscription>();
            _subscriptions[topicPattern] = list;
        }

        if (list.Any(s => ReferenceEquals(s.Handler, handler) || s.Handler.Equals(handler)))
        {
            return;
        }

        list.Add(new Subscription(topicPattern, handler, priority, BuildMatcher(topicPattern)));
        _resolved.Clear();
    }

    public void Unsubscribe(string topicPattern, Action<object> handler)
    {
        if (_subscriptions.TryGetValue(topicPattern, out List<Subscription>? list))
        {
            // A publish may still be iterating a previously resolved array. A new
            // subscription, even to the same delegate, gets its own lifetime.
            foreach (Subscription item in list)
            {
                if (item.Handler.Equals(handler))
                {
                    item.Active = false;
                }
            }

            list.RemoveAll(static item => !item.Active);
            if (list.Count == 0)
            {
                _subscriptions.Remove(topicPattern);
            }

            _resolved.Clear();
        }
    }

    public bool HasSubscribers(string topic) => Resolve(topic).Length > 0;

    public void Publish(string topic, object message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(topic);
        ArgumentNullException.ThrowIfNull(message);
        PublishedCount++;

        Subscription[] handlers = Resolve(topic);
        for (int i = 0; i < handlers.Length; i++)
        {
            Subscription subscription = handlers[i];
            if (!subscription.Active)
            {
                continue;
            }

            try
            {
                subscription.Handler(message);
            }
            catch (Exception e)
            {
                _log.LogError(e, "Handler for topic {Topic} threw while processing {MessageType}", topic, message.GetType().Name);
                _onHandlerError?.Invoke(e, subscription.Handler, message);
            }
        }
    }

    public void Register(string endpoint, Action<object> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);
        ArgumentNullException.ThrowIfNull(handler);
        _endpoints[endpoint] = handler;
    }

    public void Deregister(string endpoint) => _endpoints.Remove(endpoint);

    internal void DeregisterIfCurrent(string endpoint, Action<object> handler)
    {
        if (_endpoints.TryGetValue(endpoint, out var current) && ReferenceEquals(handler, current))
        {
            Deregister(endpoint);
        }
    }

    public bool IsRegistered(string endpoint) => _endpoints.ContainsKey(endpoint);

    public void Send(string endpoint, object message) => Dispatch(endpoint, message, null);

    private void Dispatch(string endpoint, object message, Action<Response>? registration)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!_endpoints.TryGetValue(endpoint, out Action<object>? handler))
        {
            _log.LogError("Cannot send {MessageType}: endpoint {Endpoint} is not registered", message.GetType().Name, endpoint);
            return;
        }

        SentCount++;
        try
        {
            handler(message);
        }
        catch (Exception e)
        {
            // The endpoint may have answered and re-used this id before throwing.
            if (registration is not null && message is Request failed
                && _pending.TryGetValue(failed.Id, out var current) && ReferenceEquals(current, registration))
            {
                _pending.Remove(failed.Id);
            }
            _log.LogError(e, "Endpoint {Endpoint} threw while processing {MessageType}", endpoint, message.GetType().Name);
            _onHandlerError?.Invoke(e, handler, message);
        }
    }

    public void Request(string endpoint, Request request, Action<Response> callback)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(callback);
        // Every request owns a distinct registration even when it reuses a callback.
        Action<Response> registration = response => callback(response);
        if (IsRegistered(endpoint) && !_pending.TryAdd(request.Id, registration))
        {
            throw new InvalidOperationException($"Request {request.Id} is already pending.");
        }

        Dispatch(endpoint, request, registration);
    }

    public void Respond(Response response)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (_pending.Remove(response.CorrelationId, out Action<Response>? callback))
        {
            try
            {
                callback(response);
            }
            catch (Exception e)
            {
                _log.LogError(e, "Response callback threw for correlation {CorrelationId}", response.CorrelationId);
                _onHandlerError?.Invoke(e, callback, response);
            }
        }
        else
        {
            _log.LogWarning("No pending request for correlation {CorrelationId}", response.CorrelationId);
        }
    }

    private Subscription[] Resolve(string topic)
    {
        if (_resolved.TryGetValue(topic, out Subscription[]? cached))
        {
            return cached;
        }

        List<Subscription> matches = new();
        foreach (List<Subscription> list in _subscriptions.Values)
        {
            foreach (Subscription subscription in list)
            {
                if (subscription.Matcher(topic))
                {
                    matches.Add(subscription);
                }
            }
        }

        Subscription[] result = matches.OrderByDescending(s => s.Priority).ThenBy(s => s.Sequence).ToArray();
        _resolved[topic] = result;
        return result;
    }

    private static Func<string, bool> BuildMatcher(string pattern)
    {
        if (!pattern.Contains('*') && !pattern.Contains('?'))
        {
            return topic => string.Equals(topic, pattern, StringComparison.Ordinal);
        }

        string regex = @"\A" + Regex.Escape(pattern).Replace("\\*", ".*", StringComparison.Ordinal).Replace("\\?", ".", StringComparison.Ordinal) + @"\z";
        Regex compiled = new(regex, RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline);
        return topic => compiled.IsMatch(topic);
    }

    private sealed class Subscription
    {
        private static long _counter;

        public Subscription(string pattern, Action<object> handler, int priority, Func<string, bool> matcher)
        {
            Pattern = pattern;
            Handler = handler;
            Priority = priority;
            Matcher = matcher;
            Sequence = Interlocked.Increment(ref _counter);
        }

        public bool Active { get; set; } = true;

        public string Pattern { get; }

        public Action<object> Handler { get; }

        public int Priority { get; }

        public Func<string, bool> Matcher { get; }

        public long Sequence { get; }
    }
}
