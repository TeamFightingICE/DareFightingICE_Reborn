// MenuTextItem.cs 

using System;
using UnityEngine;
using UnityEngine.EventSystems;

public class MenuTextItem : MonoBehaviour, IPointerClickHandler, IPointerEnterHandler
{
    public Action onHover;
    public Action onClick;
    public void OnPointerEnter(PointerEventData eventData) => onHover?.Invoke();
    public void OnPointerClick(PointerEventData eventData) => onClick?.Invoke();
}