using System;
using UnityEngine.UIElements;

namespace Cora.UI
{
	/// <summary>
	/// Модальне вікно підтвердження скидання (Прототип 4).
	/// Обгортка над елементом "reset-modal" з UXML: показ/приховування з плавною появою,
	/// закриття по кнопці Cancel, кліку на затемнений фон або Escape.
	/// </summary>
	public sealed class ResetConfirmDialog
	{
		private const string OpenClass = "modal--open";
		private const long FadeMs = 160;

		private readonly VisualElement _root;
		private readonly Button _cancel;
		private readonly Button _confirm;
		private IVisualElementScheduledItem _hideJob;

		/// <summary>Користувач підтвердив скидання.</summary>
		public event Action Confirmed;

		/// <summary>Чи вікно зараз відкрите.</summary>
		public bool IsOpen { get; private set; }

		public ResetConfirmDialog(VisualElement modalRoot)
		{
			_root = modalRoot ?? throw new ArgumentNullException(nameof(modalRoot));
			_cancel = _root.Q<Button>("modal-cancel");
			_confirm = _root.Q<Button>("modal-confirm");

			_root.style.display = DisplayStyle.None;
			_root.focusable = true;

			_cancel.clicked += Close;
			_confirm.clicked += OnConfirm;

			// Клік по затемненню (але не по самій картці) — закрити.
			_root.RegisterCallback<PointerDownEvent>(evt =>
			{
				if (evt.target == _root) Close();
			});

			_root.RegisterCallback<KeyDownEvent>(evt =>
			{
				if (evt.keyCode == UnityEngine.KeyCode.Escape) { Close(); evt.StopPropagation(); }
				else if (evt.keyCode == UnityEngine.KeyCode.Return || evt.keyCode == UnityEngine.KeyCode.KeypadEnter)
				{
					OnConfirm(); evt.StopPropagation();
				}
			}, TrickleDown.TrickleDown);
		}

		/// <summary>Показати вікно.</summary>
		public void Open()
		{
			if (IsOpen) return;
			IsOpen = true;

			_hideJob?.Pause();
			_root.style.display = DisplayStyle.Flex;
			// Клас додаємо в наступному кадрі, щоб спрацював USS-transition.
			_root.schedule.Execute(() =>
			{
				_root.AddToClassList(OpenClass);
				_root.Focus();
			});
		}

		/// <summary>Закрити вікно без дій.</summary>
		public void Close()
		{
			if (!IsOpen) return;
			IsOpen = false;

			_root.RemoveFromClassList(OpenClass);
			_hideJob = _root.schedule.Execute(() =>
			{
				if (!IsOpen) _root.style.display = DisplayStyle.None;
			}).StartingIn(FadeMs);
		}

		private void OnConfirm()
		{
			if (!IsOpen) return;
			Close();
			Confirmed?.Invoke();
		}

		/// <summary>Відписати обробники кнопок (при вимиканні контролера).</summary>
		public void Dispose()
		{
			_cancel.clicked -= Close;
			_confirm.clicked -= OnConfirm;
			_hideJob?.Pause();
		}
	}
}